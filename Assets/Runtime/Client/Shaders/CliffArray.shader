Shader "Ninth Age/Cliff Array"
{
    // Exported cliff shell meshes. Painted exactly like the terrain they replace, from the same globals and the tile's
    // property block (TerrainTilePaint binds it on the mesh renderer too); positions and normals come from the mesh.
    Properties
    {
        // Read by URP's shadow and depth passes; never shown.
        [HideInInspector] _BaseMap("Base Map", 2D) = "white" {}
        [HideInInspector] _BaseColor("Base Colour", Color) = (1, 1, 1, 1)
        [HideInInspector] _Cutoff("Alpha Cutoff", Range(0, 1)) = 0.5
    }

    SubShader
    {
        Tags { "Queue" = "Geometry" "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" "UniversalMaterialType" = "Lit" "IgnoreProjector" = "True" }

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }
            HLSLPROGRAM
            #pragma target 4.5

            #pragma vertex LitPassVertex
            #pragma fragment NinthAgeCliffFragment

            // -------------------------------------
            // Universal Pipeline keywords
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile _ LIGHTMAP_SHADOW_MIXING
            #pragma multi_compile _ SHADOWS_SHADOWMASK
            #pragma multi_compile _ _LIGHT_LAYERS
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile _ EVALUATE_SH_MIXED EVALUATE_SH_VERTEX
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BLENDING
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_ATLAS
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile_fragment _ _SCREEN_SPACE_OCCLUSION
            #pragma multi_compile_fragment _ _SCREEN_SPACE_IRRADIANCE
            #pragma multi_compile_fragment _ _DBUFFER_MRT1 _DBUFFER_MRT2 _DBUFFER_MRT3
            #pragma multi_compile_fragment _ _LIGHT_COOKIES
            #include_with_pragmas "Packages/com.unity.render-pipelines.core/ShaderLibrary/FoveatedRenderingKeywords.hlsl"
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Fog.hlsl"
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/RenderingLayers.hlsl"

            // -------------------------------------
            // Unity defined keywords
            #pragma multi_compile _ DIRLIGHTMAP_COMBINED
            #pragma multi_compile _ LIGHTMAP_ON
            #pragma multi_compile_fragment _ LIGHTMAP_BICUBIC_SAMPLING
            #pragma multi_compile_fragment _ REFLECTION_PROBE_ROTATION
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/ProbeVolumeVariants.hlsl"
            #pragma multi_compile _ DYNAMICLIGHTMAP_ON
            #pragma multi_compile_fragment _ DEBUG_DISPLAY
            #pragma multi_compile_instancing

            #if USE_DYNAMIC_BRANCH_FOG_KEYWORD && SHADER_API_VULKAN && SHADER_API_MOBILE
            #define SKIP_SHADOWS_LIGHT_INDEX_CHECK 1
            #endif

            // The painting needs the world position in the fragment.
            #ifndef REQUIRES_WORLD_SPACE_POS_INTERPOLATOR
            #define REQUIRES_WORLD_SPACE_POS_INTERPOLATOR
            #endif

            #include "Packages/com.unity.render-pipelines.universal/Shaders/LitInput.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/Shaders/LitForwardPass.hlsl"
            #define NA_ARRAY_MESH
            #include "TerrainArraySurface.hlsl"

            // Cliff base fade: the lowest metres of the face take the look of the ground at its foot, so the cliff rises out
            // of the scree or grass instead of standing on it with a hard line.
            #define NA_CLIFF_BASE_METRES 1.8     // height above the foot over which the face blends into the ground
            #define NA_CLIFF_BASE_RAGGED 0.7     // metres of noise on that height, so the blend line is broken
            #define NA_CLIFF_BASE_REACH 3.0      // metres out from the face where the foot's ground material is read
            #define NA_CLIFF_BASE_NORMAL 0.5     // share of the ground's normal at the very bottom
            #define NA_CLIFF_BASE_AO 0.6         // occlusion right at the foot, rising to 1 at the top of the blend

            TEXTURE2D(_NATileHeight);            // the tile's terrain heightmap (TerrainTilePaint), 257 x 257, 1 m
            float4 _NATileHeightParams;          // terrain world Y, terrain height range, 1 when bound (else 0), unused

            // Terrain world height at a position (relative to the floating origin), from the tile's heightmap.
            float NACliffGroundY(float2 positionXZ)
            {
                float2 local = positionXZ + _NAWorldOffset.xz - _NATileControlParams.xy;
                float2 uv = (clamp(local, 0.0, 256.0) + 0.5) / 257.0;
                float h = UnpackHeightmap(SAMPLE_TEXTURE2D_LOD(_NATileHeight, sampler_linear_clamp, uv, 0)) * (65535.0 / 32766.0);
                return _NATileHeightParams.x + saturate(h) * _NATileHeightParams.y;
            }

            // Blends the lowest metres of the face into the foot's ground material, triplanar with explicit gradients
            // (taken before any branch) so it is safe inside the per-pixel branch.
            void NAApplyCliffBase(inout NATerrainArraySurface surface, float3 positionWS, float3 n, float3 dpdx, float3 dpdy)
            {
                float2 outward = n.xz;
                float reach = length(outward);
                [branch]
                if (reach < 0.2) return;   // overhang roofs and flat tops: no foot to blend into
                outward /= reach;

                // The foot: the lowest ground within 8 m out from the face.
                float2 p = positionWS.xz;
                float groundY = min(min(NACliffGroundY(p + outward * 2.0), NACliffGroundY(p + outward * 4.0)), NACliffGroundY(p + outward * 8.0));
                float2 absoluteXZ = p + _NAWorldOffset.xz;
                float along = dot(absoluteXZ, float2(-outward.y, outward.x));
                float ragged = NA_CLIFF_BASE_RAGGED * 2.0 * (NARuleValueNoise(float2(along, positionWS.y) / 1.2, 1701u) - 0.5);
                float above = positionWS.y - groundY + ragged;
                float base = 1.0 - smoothstep(0.0, NA_CLIFF_BASE_METRES, above);
                [branch]
                if (base <= 0.0) return;

                NATerrainRuleResult foot = NAControlLookup(absoluteXZ + outward * NA_CLIFF_BASE_REACH);
                uint id = foot.materials[0];
                [branch]
                if (id == NA_RULE_MISSING) return;

                float4 props = _NATerrainMaterialProps[2 * id];
                float t = props.x;
                float tileSize = 1.0 / t;
                float3 q = positionWS + float3(fmod(_NAWorldOffset.x, tileSize), fmod(_NAWorldOffset.y, tileSize), fmod(_NAWorldOffset.z, tileSize));
                float3 w = pow(abs(n), 4.0);
                w /= w.x + w.y + w.z;
                float4 ahX = SAMPLE_TEXTURE2D_ARRAY_GRAD(_NATerrainAlbedoHeight, sampler_NATerrainAlbedoHeight, q.zy * t, id, dpdx.zy * t, dpdy.zy * t);
                float4 ahY = SAMPLE_TEXTURE2D_ARRAY_GRAD(_NATerrainAlbedoHeight, sampler_NATerrainAlbedoHeight, q.xz * t, id, dpdx.xz * t, dpdy.xz * t);
                float4 ahZ = SAMPLE_TEXTURE2D_ARRAY_GRAD(_NATerrainAlbedoHeight, sampler_NATerrainAlbedoHeight, q.xy * t, id, dpdx.xy * t, dpdy.xy * t);
                float4 nsX = SAMPLE_TEXTURE2D_ARRAY_GRAD(_NATerrainNormalSurface, sampler_NATerrainNormalSurface, q.zy * t, id, dpdx.zy * t, dpdy.zy * t);
                float4 nsY = SAMPLE_TEXTURE2D_ARRAY_GRAD(_NATerrainNormalSurface, sampler_NATerrainNormalSurface, q.xz * t, id, dpdx.xz * t, dpdy.xz * t);
                float4 nsZ = SAMPLE_TEXTURE2D_ARRAY_GRAD(_NATerrainNormalSurface, sampler_NATerrainNormalSurface, q.xy * t, id, dpdx.xy * t, dpdy.xy * t);
                float3 albedo = w.x * ahX.rgb + w.y * ahY.rgb + w.z * ahZ.rgb;
                float3 normal = normalize(
                    w.x * NAWhiteoutX(NAUnpackArrayNormal(nsX, props.y), n) +
                    w.y * NAWhiteoutY(NAUnpackArrayNormal(nsY, props.y), n) +
                    w.z * NAWhiteoutZ(NAUnpackArrayNormal(nsZ, props.y), n));
                float smoothness = dot(w, float3(nsX.b, nsY.b, nsZ.b));
                float occlusion = dot(w, float3(nsX.a, nsY.a, nsZ.a));

                surface.albedo = (half3)lerp((float3)surface.albedo, albedo, base);
                surface.normalWS = (half3)normalize(lerp((float3)surface.normalWS, normal, base * NA_CLIFF_BASE_NORMAL));
                surface.smoothness = (half)lerp((float)surface.smoothness, smoothness, base);
                surface.occlusion = (half)(lerp((float)surface.occlusion, occlusion, base)
                    * lerp(NA_CLIFF_BASE_AO, 1.0, smoothstep(0.0, NA_CLIFF_BASE_METRES, above)));
            }

            void NinthAgeCliffFragment(
                Varyings input,
                out half4 outColor : SV_Target0
            #if defined(_WRITE_RENDERING_LAYERS)
                , out uint outRenderingLayers : SV_Target1
            #endif
            )
            {
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

                float3 cliffNormal = normalize(input.normalWS);
                float3 dpdx = ddx(input.positionWS), dpdy = ddy(input.positionWS);   // before any branch
                NATerrainArraySurface surface = NASampleArraySurface(input.positionWS, cliffNormal, true);
                [branch]
                if (_NATileHeightParams.z > 0.0 && _NATileControlParams.w > 0.0)
                    NAApplyCliffBase(surface, input.positionWS, cliffNormal, dpdx, dpdy);

                InputData inputData;
                InitializeInputData(input, half3(0.0h, 0.0h, 1.0h), inputData);
                inputData.normalWS = surface.normalWS;

            #if defined(_DBUFFER)
                half3 decalSpecular = half3(0.0h, 0.0h, 0.0h);
                ApplyDecal(input.positionCS, surface.albedo, decalSpecular,
                           inputData.normalWS, surface.metallic,
                           surface.occlusion, surface.smoothness);
            #endif

                InitializeBakedGIData(input, inputData);
                // Rain darkens and glosses the rock; under the low cloud the sky light is the deck's.
                float4 wet = NAWeatherWet(input.positionWS, inputData.normalWS, 0.5, surface.albedo, surface.smoothness);
                surface.albedo = (half3)wet.rgb;
                surface.smoothness = (half)wet.a;
                inputData.bakedGI *= (half)NAWeatherSkyLightScale(input.positionWS);

                half4 colour = UniversalFragmentPBR(
                    inputData, surface.albedo, surface.metallic,
                    half3(0.0h, 0.0h, 0.0h), surface.smoothness,
                    surface.occlusion, half3(0.0h, 0.0h, 0.0h),
                    1.0h);

                colour.rgb = MixFog(colour.rgb, inputData.fogCoord);
                outColor = half4(colour.rgb, 1.0h);

            #if defined(_WRITE_RENDERING_LAYERS)
                outRenderingLayers = EncodeMeshRenderingLayer();
            #endif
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

            // Directional and punctual light shadows apply normal bias differently.
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW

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

            #include "Packages/com.unity.render-pipelines.universal/Shaders/LitInput.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/Shaders/DepthOnlyPass.hlsl"
            ENDHLSL
        }

        // Writes the painted normals to _CameraNormalsTexture, so SSAO sees the same detail as the terrain's own pass.
        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }

            ZWrite On
            Cull Back

            HLSLPROGRAM
            #pragma target 4.5

            #pragma vertex NinthAgeCliffDepthNormalsVertex
            #pragma fragment NinthAgeCliffDepthNormalsFragment

            #pragma multi_compile_instancing
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/RenderingLayers.hlsl"

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #define NA_ARRAY_MESH
            #include "TerrainArraySurface.hlsl"

            struct NACliffAttributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct NACliffVaryings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 normalWS   : TEXCOORD1;
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_VERTEX_OUTPUT_STEREO
            };

            NACliffVaryings NinthAgeCliffDepthNormalsVertex(NACliffAttributes input)
            {
                NACliffVaryings output = (NACliffVaryings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, output);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                output.positionWS = TransformObjectToWorld(input.positionOS.xyz);
                output.positionCS = TransformWorldToHClip(output.positionWS);
                output.normalWS = TransformObjectToWorldNormal(input.normalOS);
                return output;
            }

            void NinthAgeCliffDepthNormalsFragment(
                NACliffVaryings input,
                out half4 outNormalWS : SV_Target0
            #if defined(_WRITE_RENDERING_LAYERS)
                , out uint outRenderingLayers : SV_Target1
            #endif
            )
            {
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                NATerrainArraySurface surface = NASampleArraySurface(input.positionWS, normalize(input.normalWS), false);
                outNormalWS = half4(surface.normalWS, 0.0h);
            #if defined(_WRITE_RENDERING_LAYERS)
                outRenderingLayers = EncodeMeshRenderingLayer();
            #endif
            }
            ENDHLSL
        }
    }

    Fallback "Hidden/Universal Render Pipeline/FallbackError"
}
