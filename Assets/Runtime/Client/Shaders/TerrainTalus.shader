Shader "Ninth Age/Terrain Talus"
{
    // Talus rocks baked at export (TerrainTileTalus): one mesh per tile, also its collider. Each rock is textured triplanar
    // from the terrain arrays with the local rock's Rock face material, darkened, dusted with the ground's colour on top,
    // and blended into the ground material at its base, like the scattered stones. Both materials are looked up per rock
    // from the tile's paint maps (the property block TerrainTilePaint binds on this renderer).
    // River boulders (TerrainTileBoulders) use it too, and are wet where the water reaches them.
    // UV0 = the rock's centre (terrain-local X, Z); UV1 = the vertex's height above the ground (metres), 0 dry .. 1 wet.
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
            #pragma vertex TalusVertex
            #pragma fragment TalusFragment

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

            #define NA_TALUS_UV_SCALE 2.0        // rocks read the rock material at this many times its tile density
            #define NA_TALUS_DARKEN 0.75         // loose rock is dirtier and darker than the clean rock face
            #define NA_TALUS_DUST 0.3            // share of the ground's (half-desaturated) colour dusted onto upward faces
            #define NA_TALUS_GROUND_BLEND 0.15   // metres above the ground over which the base takes the ground's look
            #define NA_TALUS_WET_DARKEN 0.55     // colour of wet rock, as a share of dry
            #define NA_TALUS_WET_SMOOTH 0.72     // smoothness of wet rock
            #define NA_TALUS_CONTACT_AO 0.5      // occlusion where the rock meets the ground, rising to 1 above the blend

            struct TalusAttributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float2 centre : TEXCOORD0;
                float2 state : TEXCOORD1;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct TalusVaryings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 normalWS : TEXCOORD1;
                nointerpolation uint2 materials : TEXCOORD2;   // rock, ground (palette ids)
                float2 state : TEXCOORD3;                      // metres above the ground, wet
                float fogFactor : TEXCOORD4;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            // The palette ids a rock wears: the local rock's Rock face (else Scree) material from the tile's ID map, and the
            // strongest ground material under it from the control map (the rock material when the tile is unpainted).
            uint2 NATalusMaterials(float2 centreLocal, float centreY)
            {
                float2 absoluteXZ = _NATileOrigin.xy + centreLocal;
                int2 cell = (int2)round((absoluteXZ - _NATileIDOrigin.xy) / _NATileIDOrigin.z);
                uint rock = NARuleStoneMaterial(float3(absoluteXZ.x, centreY, absoluteXZ.y), NADecodeRuleIDs(NALoadTileIDs(cell)));
                uint ground = rock;
                if (_NATileControlParams.w > 0.0)
                {
                    uint id = NAControlLookup(absoluteXZ).materials[0];
                    if (id != NA_RULE_MISSING) ground = id;
                }
                return uint2(rock, ground);
            }

            TalusVaryings TalusVertex(TalusAttributes input)
            {
                TalusVaryings output = (TalusVaryings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                output.positionWS = TransformObjectToWorld(input.positionOS.xyz);
                output.positionCS = TransformWorldToHClip(output.positionWS);
                output.normalWS = TransformObjectToWorldNormal(input.normalOS);
                output.materials = NATalusMaterials(input.centre, output.positionWS.y - input.state.x);
                output.state = input.state;
                output.fogFactor = ComputeFogFactor(output.positionCS.z);
                return output;
            }

            half4 TalusFragment(TalusVaryings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
            #if defined(LOD_FADE_CROSSFADE)
                LODFadeCrossFade(input.positionCS);
            #endif
                float3 n = normalize(input.normalWS);
                uint id = input.materials.x;
                uint groundID = input.materials.y;
                if (id == NA_RULE_MISSING) id = groundID;

                float4 props = _NATerrainMaterialProps[2 * id];
                float t = props.x * NA_TALUS_UV_SCALE;
                float tileSize = 1.0 / t;
                float3 p = input.positionWS + float3(fmod(_NAWorldOffset.x, tileSize), fmod(_NAWorldOffset.y, tileSize), fmod(_NAWorldOffset.z, tileSize));
                float3 w = pow(abs(n), 4.0);
                w /= w.x + w.y + w.z;
                float2 uvX = p.zy * t, uvY = p.xz * t, uvZ = p.xy * t;
                float4 ahX = SAMPLE_TEXTURE2D_ARRAY(_NATerrainAlbedoHeight, sampler_NATerrainAlbedoHeight, uvX, id);
                float4 ahY = SAMPLE_TEXTURE2D_ARRAY(_NATerrainAlbedoHeight, sampler_NATerrainAlbedoHeight, uvY, id);
                float4 ahZ = SAMPLE_TEXTURE2D_ARRAY(_NATerrainAlbedoHeight, sampler_NATerrainAlbedoHeight, uvZ, id);
                float4 nsX = SAMPLE_TEXTURE2D_ARRAY(_NATerrainNormalSurface, sampler_NATerrainNormalSurface, uvX, id);
                float4 nsY = SAMPLE_TEXTURE2D_ARRAY(_NATerrainNormalSurface, sampler_NATerrainNormalSurface, uvY, id);
                float4 nsZ = SAMPLE_TEXTURE2D_ARRAY(_NATerrainNormalSurface, sampler_NATerrainNormalSurface, uvZ, id);
                float3 albedo = w.x * ahX.rgb + w.y * ahY.rgb + w.z * ahZ.rgb;
                float3 normal = normalize(
                    w.x * NAWhiteoutX(NAUnpackArrayNormal(nsX, props.y), n) +
                    w.y * NAWhiteoutY(NAUnpackArrayNormal(nsY, props.y), n) +
                    w.z * NAWhiteoutZ(NAUnpackArrayNormal(nsZ, props.y), n));
                float smoothness = dot(w, float3(nsX.b, nsY.b, nsZ.b));
                float occlusion = dot(w, float3(nsX.a, nsY.a, nsZ.a));

                // The ground material, top-projected the way the terrain draws it.
                float4 groundProps = _NATerrainMaterialProps[2 * groundID];
                float groundTile = 1.0 / groundProps.x;
                float2 groundUV = (input.positionWS.xz + float2(fmod(_NAWorldOffset.x, groundTile), fmod(_NAWorldOffset.z, groundTile))) * groundProps.x;
                float4 groundAH = SAMPLE_TEXTURE2D_ARRAY(_NATerrainAlbedoHeight, sampler_NATerrainAlbedoHeight, groundUV, groundID);
                float4 groundNS = SAMPLE_TEXTURE2D_ARRAY(_NATerrainNormalSurface, sampler_NATerrainNormalSurface, groundUV, groundID);

                // Dirty the rock: darker overall, dust on upward faces, and its base taking the ground's colour, normal and
                // occlusion, so it sits in the terrain.
                // Water washes the dust off and leaves no soil at the foot.
                float wet = saturate(input.state.y);
                float base = (1.0 - smoothstep(0.0, NA_TALUS_GROUND_BLEND, input.state.x)) * (1.0 - 0.7 * wet);
                float dust = NA_TALUS_DUST * smoothstep(0.3, 0.9, n.y) * (1.0 - base) * (1.0 - wet);
                float3 dustAlbedo = lerp(groundAH.rgb, dot(groundAH.rgb, float3(0.3, 0.59, 0.11)).xxx, 0.5);
                albedo *= NA_TALUS_DARKEN;
                albedo = lerp(albedo, dustAlbedo, dust);
                albedo = lerp(albedo, groundAH.rgb, base);
                float3 groundNormal = NAWhiteoutY(NAUnpackArrayNormal(groundNS, groundProps.y), float3(0.0, 1.0, 0.0));
                normal = normalize(lerp(normal, groundNormal, 0.6 * base));
                smoothness = lerp(smoothness, groundNS.b, base);
                occlusion = lerp(occlusion, groundNS.a, base)
                    * lerp(NA_TALUS_CONTACT_AO, 1.0, smoothstep(0.0, NA_TALUS_GROUND_BLEND, input.state.x));
                albedo *= lerp(1.0, NA_TALUS_WET_DARKEN, wet);
                smoothness = lerp(smoothness, max(smoothness, NA_TALUS_WET_SMOOTH), wet);

                InputData inputData = (InputData)0;
                inputData.positionWS = input.positionWS;
                inputData.positionCS = input.positionCS;
                inputData.normalWS = normal;
                inputData.viewDirectionWS = GetWorldSpaceNormalizeViewDir(input.positionWS);
                inputData.shadowCoord = TransformWorldToShadowCoord(input.positionWS);
                inputData.fogCoord = input.fogFactor;
                inputData.bakedGI = SampleSH(normal);
                inputData.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(input.positionCS);
                inputData.shadowMask = half4(1.0h, 1.0h, 1.0h, 1.0h);

                half4 colour = UniversalFragmentPBR(inputData, (half3)albedo, (half)props.z, half3(0.0h, 0.0h, 0.0h),
                    (half)smoothness, (half)occlusion, half3(0.0h, 0.0h, 0.0h), 1.0h);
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
            #pragma vertex TalusDepthNormalsVertex
            #pragma fragment TalusDepthNormalsFragment
            #pragma multi_compile_instancing
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT
            #pragma multi_compile _ LOD_FADE_CROSSFADE

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #if defined(LOD_FADE_CROSSFADE)
                #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/LODCrossFade.hlsl"
            #endif

            struct TalusDepthAttributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct TalusDepthVaryings
            {
                float4 positionCS : SV_POSITION;
                float3 normalWS : TEXCOORD0;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            TalusDepthVaryings TalusDepthNormalsVertex(TalusDepthAttributes input)
            {
                TalusDepthVaryings output = (TalusDepthVaryings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                output.normalWS = TransformObjectToWorldNormal(input.normalOS);
                return output;
            }

            half4 TalusDepthNormalsFragment(TalusDepthVaryings input) : SV_Target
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
