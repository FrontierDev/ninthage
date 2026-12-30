Shader "Ninth Age/Cliff Array"
{
    // Exported cliff shell meshes. Steep faces wear the relief of broken, bedded stone that the studio's rocks wear
    // (RockSurface.hlsl), in the local rock and at the scale of a cliff; flatter faces (ledge tops, the rim) are painted
    // exactly like the terrain, from the same globals and the tile's property block (TerrainTilePaint binds it on the mesh
    // renderer too). Positions and normals come from the mesh.
    // Cave shells (CaveBake) are drawn by the same shader: they carry texture coordinates, which cliff shells don't. There every
    // face is the local rock, daylight fades in from the mouth, and floors worn by feet are darker and smoother.
    Properties
    {
        // The studio's pictures of broken stone (Assets/Generated/Rocks/tex_rock_relief_1.asset).
        [NoScaleOffset] _RockRelief("Relief pictures", 2DArray) = "" {}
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
            #define NA_CAVE_COVER                // cave shells lay dirt, gravel and mud on their floors (TerrainArraySurface.hlsl)
            #include "TerrainArraySurface.hlsl"
            #include "RockSurface.hlsl"

            // The rock on steep faces. RockSurface reads the grain as round(16 g) / 4 (at least 0.5): 0.125 gives pictures of
            // 8 m with 0.34 m of relief, and the same pictures again at 38 m for the broad shape.
            #define NA_CLIFF_ROCK_GRAIN 0.125
            #define NA_CLIFF_ROCK_PICTURE 1.0    // the layered picture (0 weathered, 1 layered, 2 cracked)
            #define NA_CLIFF_OVERGROWN 0.6       // how much of the foot's ground material lies on flat ledges
            #define NA_CLIFF_ROCK_RAGGED 0.12    // noise on the normal's y where painting turns to rock, so that line is broken
            #define NA_CLIFF_FOOT_REACH 3.0      // metres out from the face where the foot's ground material is read
            #define NA_CLIFF_GROUND_IN 2.0       // metres back into the hill where the ground under a place is read as well
            #define NA_CAVE_AMBIENT 0.04         // the share of the sky's light that is left deep in a cave
            #define NA_CAVE_WORN_SHADE 0.78      // how dark the rock is where it is worn by feet
            #define NA_CAVE_WORN_SMOOTHNESS 0.42 // how smooth it is there
            #define NA_CAVE_WORN_FLAT 0.7        // how much of the rock's relief feet have worn away
            #define NA_CAVE_COVER_FLAT_FROM 0.55 // cave faces flatter than this (normal y) begin to take the ground the cover lays
            #define NA_CAVE_COVER_FLAT_FULL 0.8  // and from this take all of it: the walls stay rock
            #define NA_CAVE_WET_SHADE 0.6        // how dark soaked cave rock is
            #define NA_CAVE_WET_SMOOTHNESS 0.7   // how glossy it is

            // The cave's cover volume (CaveCover.cs), bound per renderer by CaveShellPaint: R dirt, G gravel, B mud, A wetness.
            TEXTURE3D(_NACaveCover);
            float4 _NACaveCoverOrigin;           // world position of the first texel's middle; w = texels per metre
            float4 _NACaveCoverSize;             // 1 / texel count on each axis; w = 1 when one is bound, 0 when not

            // What RockSurface needs to draw the cliff at this pixel: the local rock's Rock face material from the tile's ID
            // map, and the strongest ground material a little way out from the face (on flat tops, the one at the place itself).
            // rock is NA_RULE_MISSING where the tile has no ID map. In a cave there is no ground material: the terrain's paint
            // belongs to the land far above.
            NARock NACliffRock(float3 positionWS, float3 n, bool cave)
            {
                float3 absolutePosition = positionWS + _NAWorldOffset.xyz;
                NARock r;
                r.positionWS = positionWS;
                r.normalWS = n;
                r.baked = float4(1.0, 0.5, 0.5, NA_CLIFF_ROCK_GRAIN);   // open to the sky, no edge, height unused, grain
                r.picture = NA_CLIFF_ROCK_PICTURE;
                r.overgrown = cave ? 0.0 : NA_CLIFF_OVERGROWN;
                r.rock = NA_RULE_MISSING;
                r.ground = NA_RULE_MISSING;
                [branch]
                if (_NATileIDOrigin.w > 0.0)
                {
                    int2 cell = (int2)round((absolutePosition.xz - _NATileIDOrigin.xy) / _NATileIDOrigin.z);
                    r.rock = NARuleStoneMaterial(absolutePosition, NADecodeRuleIDs(NALoadTileIDs(cell)));
                }
                float reach = length(n.xz);
                float2 foot = reach >= 0.2 ? n.xz / reach * NA_CLIFF_FOOT_REACH : float2(0.0, 0.0);
                [branch]
                if (_NATileControlParams.w > 0.0 && !cave) r.ground = NAControlLookup(absolutePosition.xz + foot).materials[0];
                return r;
            }

            // The height of the ground at the foot of the face: the lowest terrain within 8 m out from it. Overhang roofs and
            // flat tops have no foot, and neither does a tile without its heightmap: far below, so no soil climbs on.
            float NACliffFootY(float3 positionWS, float3 n)
            {
                float reach = length(n.xz);
                if (reach < 0.2 || _NATileHeightParams.z <= 0.0) return positionWS.y - 1000.0;
                float2 outward = n.xz / reach;
                float2 p = positionWS.xz;
                return min(min(NARockGroundY(p + outward * 2.0, 0.0), NARockGroundY(p + outward * 4.0, 0.0)), NARockGroundY(p + outward * 8.0, 0.0));
            }

            // How level the ground itself is under a place on the mesh, as the y of the terrain's own normal: 1 flat, 0 a
            // wall. Read from the tile's heightmap NA_ROCK_GROUND_STEP metres either way, here and NA_CLIFF_GROUND_IN
            // metres back into the hill, keeping the steeper: the shell is pushed out from the face it stands on, so at a
            // place on a face its own XZ can already be past the foot. 0 (all rock) where no heightmap is bound.
            float NACliffGroundUp(float2 xz, float3 n)
            {
                if (_NATileHeightParams.z <= 0.0) return 0.0;
                float2 flat = n.xz;
                float2 inward = dot(flat, flat) > 1e-8 ? -normalize(flat) * NA_CLIFF_GROUND_IN : float2(0.0, 0.0);
                float up = 1.0;
                [unroll]
                for (int i = 0; i < 2; i++)
                {
                    float2 p = xz + inward * i;
                    float dx = NARockGroundY(p + float2(NA_ROCK_GROUND_STEP, 0.0), 0.0) - NARockGroundY(p - float2(NA_ROCK_GROUND_STEP, 0.0), 0.0);
                    float dz = NARockGroundY(p + float2(0.0, NA_ROCK_GROUND_STEP), 0.0) - NARockGroundY(p - float2(0.0, NA_ROCK_GROUND_STEP), 0.0);
                    up = min(up, rsqrt(1.0 + (dx * dx + dz * dz) / (4.0 * NA_ROCK_GROUND_STEP * NA_ROCK_GROUND_STEP)));
                }
                return up;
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

                // A cave shell carries x = daylight (1 at the mouth, 0 deep in) and y = 1 + wear by feet; a cliff shell has none.
                bool cave = input.uv.y >= 0.5;
                float daylight = cave ? saturate(input.uv.x) : 1.0;
                float worn = cave ? saturate(input.uv.y - 1.0) : 0.0;

                // Both surfaces are worked out for every pixel: each takes screen-space derivatives, which a branch would break.
                float3 cliffNormal = normalize(input.normalWS);
                NARock rock = NACliffRock(input.positionWS, cliffNormal, cave);
                bool found = rock.rock != NA_RULE_MISSING;
                if (!found) rock.rock = 0u;   // only so that the reads below stay in range; its share is 0

                // How much of this place is bare rock comes from the ground's own slope, not from the mesh's normal. The
                // shell is pushed out by metres of buttress noise, so its normal swings from facet to facet, and keying the
                // rock on it drew whole triangles as painted ground: pale, flat patches with straight edges in the middle of
                // a face, and no agreement with the terrain where the mesh ends. The ground's slope is smooth, it carries
                // the ledges the terrain itself has, and it is what the terrain shader keys its own beds on.
                float3 absolutePosition = input.positionWS + _NAWorldOffset.xyz;
                float ragged = NA_CLIFF_ROCK_RAGGED * 2.0 * (NARuleValueNoise(absolutePosition.xz / 2.3 + absolutePosition.y * 0.37, 1711u) - 0.5);
                float share = found ? (cave ? 1.0 : 1.0 - smoothstep(NA_CLIFF_ROCK_FULL_COS, NA_CLIFF_ROCK_NONE_COS,
                    NACliffGroundUp(input.positionWS.xz, cliffNormal) + ragged)) : 0.0;

                // A cave's floors wear the ground its cover volume lays there (dirt, gravel, mud) in place of rock, and all of its
                // surfaces take the wetness. Only faces turned up take the ground: the walls stay rock.
                float4 cover = float4(0.0, 0.0, 0.0, 0.0);
                [branch]
                if (cave && _NACaveCoverSize.w > 0.0)
                {
                    float3 coverUVW = ((absolutePosition - _NACaveCoverOrigin.xyz) * _NACaveCoverOrigin.w + 0.5) * _NACaveCoverSize.xyz;
                    cover = SAMPLE_TEXTURE3D_LOD(_NACaveCover, sampler_linear_clamp, coverUVW, 0);
                    cover.rgb *= smoothstep(NA_CAVE_COVER_FLAT_FROM, NA_CAVE_COVER_FLAT_FULL, cliffNormal.y);
                }
                naCaveCover = cover.rgb;
                naCaveWet = cover.a;
                share *= 1.0 - saturate(cover.r + cover.g + cover.b);

                // The painting is told the same, so that where it shows through it wears the rock the rock path draws.
                NATerrainArraySurface surface = NASampleArraySurface(input.positionWS, cliffNormal, true, float2(0.0, 0.0), share);
                float footY = cave ? input.positionWS.y - 1000.0 : NACliffFootY(input.positionWS, cliffNormal);   // no soil climbs a cave wall
                NATerrainArraySurface stone = NARockSurfaceOn(rock, _MainLightPosition.xyz, footY);
                surface.albedo = (half3)lerp((float3)surface.albedo, (float3)stone.albedo, share);
                surface.normalWS = (half3)normalize(lerp((float3)surface.normalWS, (float3)stone.normalWS, share));
                surface.metallic = (half)lerp((float)surface.metallic, (float)stone.metallic, share);
                surface.smoothness = (half)lerp((float)surface.smoothness, (float)stone.smoothness, share);
                surface.occlusion = (half)lerp((float)surface.occlusion, (float)stone.occlusion, share);

                // Feet wear a cave's floor darker, smoother and flatter along its paths.
                surface.albedo = (half3)((float3)surface.albedo * lerp(1.0, NA_CAVE_WORN_SHADE, worn));
                surface.normalWS = (half3)normalize(lerp((float3)surface.normalWS, cliffNormal, worn * NA_CAVE_WORN_FLAT));
                surface.smoothness = (half)lerp((float)surface.smoothness, NA_CAVE_WORN_SMOOTHNESS, worn);

                // A damp or wet cave's rock is darker and glistens; its ground was wetted with it, above.
                float soaked = cover.a * share;
                surface.albedo = (half3)((float3)surface.albedo * lerp(1.0, NA_CAVE_WET_SHADE, soaked));
                surface.smoothness = (half)lerp((float)surface.smoothness, NA_CAVE_WET_SMOOTHNESS, soaked);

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
                // Rain darkens and glosses the rock; under the low cloud the sky light is the deck's. Neither reaches far into a cave,
                // where only a little of the sky's light is left.
                float4 wet = NAWeatherWet(input.positionWS, inputData.normalWS, 0.5, surface.albedo, surface.smoothness);
                surface.albedo = (half3)lerp((float3)surface.albedo, wet.rgb, daylight);
                surface.smoothness = (half)lerp((float)surface.smoothness, wet.a, daylight);
                inputData.bakedGI *= (half)(NAWeatherSkyLightScale(input.positionWS) * lerp(NA_CAVE_AMBIENT, 1.0, daylight));

                half4 colour = UniversalFragmentPBR(
                    inputData, surface.albedo, surface.metallic,
                    half3(0.0h, 0.0h, 0.0h), surface.smoothness,
                    surface.occlusion, half3(0.0h, 0.0h, 0.0h),
                    1.0h);

                // The sun does not reach deep into a cave, but its shadows end at 50 m: take its light back off by hand, as far as the
                // daylight has faded. Lamps and torches (additional lights) are left alone.
                [branch]
                if (daylight < 1.0)
                {
                    BRDFData brdf;
                    half alpha = 1.0h;
                    InitializeBRDFData(surface.albedo, surface.metallic, half3(0.0h, 0.0h, 0.0h), surface.smoothness, alpha, brdf);
                    Light sun = GetMainLight(inputData.shadowCoord, inputData.positionWS, inputData.shadowMask);
                    half3 direct = LightingPhysicallyBased(brdf, sun, inputData.normalWS, inputData.viewDirectionWS);
                    colour.rgb = max(colour.rgb - direct * (half)(1.0 - daylight), half3(0.0h, 0.0h, 0.0h));
                }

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
                // The lit pass draws a steep face with the rock surface, not with the painted ground, so painting the ground
                // here as well, only to take its normal, cost a full surface for every cliff pixel and agreed with nothing
                // that shows. Occlusion is worked out from the face itself.
                outNormalWS = half4(normalize(input.normalWS), 0.0h);
            #if defined(_WRITE_RENDERING_LAYERS)
                outRenderingLayers = EncodeMeshRenderingLayer();
            #endif
            }
            ENDHLSL
        }
    }

    Fallback "Hidden/Universal Render Pipeline/FallbackError"
}
