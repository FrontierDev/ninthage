Shader "Ninth Age/Atmospheric Perspective"
{
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" }
        Pass
        {
            Name "AtmosphericOpaque"
            ZTest Always
            ZWrite Off
            Cull Off
            Blend One OneMinusSrcAlpha
            ColorMask RGB

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment FragAtmosphericOpaque
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"
            #include "AtmosphericPerspective.hlsl"
            #include "LocalFogSampling.hlsl"

            TEXTURE2D(_NinthAgeAtmosphericDepth);
            float4 _NinthAgeAtmosphericSize;

            float4 FragAtmosphericOpaque(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                uint2 pixel = min((uint2)input.positionCS.xy,
                    (uint2)_NinthAgeAtmosphericSize.xy-1u);
                float raw = LOAD_TEXTURE2D(_NinthAgeAtmosphericDepth,pixel).r;
                // Skip the cleared depth value, not a broad far-plane epsilon.
            #if UNITY_REVERSED_Z
                bool sky = raw <= 0.0;
                float ndcDepth = raw;
            #else
                bool sky = raw >= 1.0;
                float ndcDepth = lerp(UNITY_NEAR_CLIP_VALUE,1.0,raw);
            #endif
                float2 uv = ((float2)pixel+0.5)*_NinthAgeAtmosphericSize.zw;
                if (sky)
                {
                    if (_NinthAgeLocalFogDepth.w < 0.5) return 0.0;
                    float4 prefix = LocalFogPrefix(uv,_NinthAgeLocalFogDepth.x,true);
                    return float4(prefix.rgb,1.0-prefix.a);
                }
                float3 target = ComputeWorldSpacePosition(uv,ndcDepth,UNITY_MATRIX_I_VP);
                float4 prefix = NinthAgeCombinedFog(uv,GetCameraPositionWS(),target);
                return float4(prefix.rgb,1.0-prefix.a);
            }
            ENDHLSL
        }
    }
    Fallback Off
}
