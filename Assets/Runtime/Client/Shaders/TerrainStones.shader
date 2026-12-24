Shader "Ninth Age/Terrain Stones"
{
    // Small stones scattered by StoneGeneration.compute and drawn with one indirect call per tile. Each stone is
    // textured triplanar from the terrain material arrays (the material id it carries), lit by URP, and casts shadows.
    SubShader
    {
        Tags { "Queue" = "Geometry" "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" }

        HLSLINCLUDE
        #pragma target 4.5
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #define UNITY_INDIRECT_DRAW_ARGS IndirectDrawIndexedArgs
        #include "UnityIndirect.cginc"
        #include "TerrainStone.hlsl"

        StructuredBuffer<TerrainStone> _Stones;
        float4 _TerrainOrigin;

        struct StoneAttributes
        {
            float3 positionOS : POSITION;
            float3 normalOS : NORMAL;
        };

        float3 NAStoneRotate(float4 q, float3 v)
        {
            float3 t = 2.0 * cross(q.xyz, v);
            return v + q.w * t + cross(q.xyz, t);
        }

        // World position and normal of one mesh vertex of one stone, and the material id it is textured with.
        void NAStoneTransform(StoneAttributes input, uint instanceID, out float3 positionWS, out float3 normalWS, out uint material)
        {
            TerrainStone stone = _Stones[GetIndirectInstanceID(instanceID)];
            float3 scale = 0.5 * stone.positionSize.w * stone.stretch.xyz;   // the mesh is a unit-radius stone
            positionWS = stone.positionSize.xyz + _TerrainOrigin.xyz + NAStoneRotate(stone.rotation, input.positionOS * scale);
            normalWS = normalize(NAStoneRotate(stone.rotation, input.normalOS / scale));
            material = (uint)stone.stretch.w;
        }
        ENDHLSL

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }
            Cull Back

            HLSLPROGRAM
            #pragma vertex StoneVertex
            #pragma fragment StoneFragment

            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile _ _LIGHT_LAYERS
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile_fragment _ _SCREEN_SPACE_OCCLUSION
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Fog.hlsl"

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #define NA_ARRAY_MESH
            #include "TerrainArraySurface.hlsl"

            #define NA_STONE_UV_SCALE 3.0      // stones read the material at this many times its tile density
            #define NA_STONE_UNDERSIDE_AO 0.45 // occlusion at the bottom of a stone, rising to 1 at its top

            struct StoneVaryings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 normalWS : TEXCOORD1;
                nointerpolation uint material : TEXCOORD2;
                float heightOS : TEXCOORD3;
                float fogFactor : TEXCOORD4;
            };

            StoneVaryings StoneVertex(StoneAttributes input, uint instanceID : SV_InstanceID)
            {
                InitIndirectDrawArgs(0);
                StoneVaryings output;
                NAStoneTransform(input, instanceID, output.positionWS, output.normalWS, output.material);
                output.positionCS = TransformWorldToHClip(output.positionWS);
                output.heightOS = input.positionOS.y;
                output.fogFactor = ComputeFogFactor(output.positionCS.z);
                return output;
            }

            half4 StoneFragment(StoneVaryings input) : SV_Target
            {
                float3 n = normalize(input.normalWS);
                uint id = input.material;
                float4 props = _NATerrainMaterialProps[2 * id];
                float t = props.x * NA_STONE_UV_SCALE;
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
                float occlusion = dot(w, float3(nsX.a, nsY.a, nsZ.a))
                    * lerp(NA_STONE_UNDERSIDE_AO, 1.0, saturate(input.heightOS * 0.5 + 0.5));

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
            #pragma vertex StoneShadowVertex
            #pragma fragment StoneShadowFragment
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"

            float3 _LightDirection;
            float3 _LightPosition;

            float4 StoneShadowVertex(StoneAttributes input, uint instanceID : SV_InstanceID) : SV_POSITION
            {
                InitIndirectDrawArgs(0);
                float3 positionWS, normalWS;
                uint material;
                NAStoneTransform(input, instanceID, positionWS, normalWS, material);
            #if defined(_CASTING_PUNCTUAL_LIGHT_SHADOW)
                float3 lightDirectionWS = normalize(_LightPosition - positionWS);
            #else
                float3 lightDirectionWS = _LightDirection;
            #endif
                float4 positionCS = TransformWorldToHClip(ApplyShadowBias(positionWS, normalWS, lightDirectionWS));
            #if UNITY_REVERSED_Z
                positionCS.z = min(positionCS.z, UNITY_NEAR_CLIP_VALUE);
            #else
                positionCS.z = max(positionCS.z, UNITY_NEAR_CLIP_VALUE);
            #endif
                return positionCS;
            }

            half4 StoneShadowFragment() : SV_Target { return 0; }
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
            #pragma vertex StoneDepthVertex
            #pragma fragment StoneDepthFragment

            float4 StoneDepthVertex(StoneAttributes input, uint instanceID : SV_InstanceID) : SV_POSITION
            {
                InitIndirectDrawArgs(0);
                float3 positionWS, normalWS;
                uint material;
                NAStoneTransform(input, instanceID, positionWS, normalWS, material);
                return TransformWorldToHClip(positionWS);
            }

            half4 StoneDepthFragment(float4 positionCS : SV_POSITION) : SV_Target { return positionCS.z; }
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }
            ZWrite On
            Cull Back

            HLSLPROGRAM
            #pragma vertex StoneDepthNormalsVertex
            #pragma fragment StoneDepthNormalsFragment
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT

            struct StoneNormalVaryings
            {
                float4 positionCS : SV_POSITION;
                float3 normalWS : TEXCOORD0;
            };

            StoneNormalVaryings StoneDepthNormalsVertex(StoneAttributes input, uint instanceID : SV_InstanceID)
            {
                InitIndirectDrawArgs(0);
                StoneNormalVaryings output;
                float3 positionWS;
                uint material;
                NAStoneTransform(input, instanceID, positionWS, output.normalWS, material);
                output.positionCS = TransformWorldToHClip(positionWS);
                return output;
            }

            half4 StoneDepthNormalsFragment(StoneNormalVaryings input) : SV_Target
            {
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

    Fallback Off
}
