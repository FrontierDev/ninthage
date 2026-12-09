Shader "Ninth Age/Local Fog Injection"
{
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" }
        Pass
        {
            Name "InjectLocalFog"
            ZTest Always
            ZWrite Off
            Cull Off
            Blend Off
            ColorMask RGBA
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment FragInject
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"
            #include "LocalFogGrid.hlsl"
            #include "LocalFogDensity.hlsl"

            float4 _NinthAgeLocalFogAmbient;
            TEXTURE2D(_NinthAgeLocalFogCloudCookie);
            float4 _NinthAgeLocalFogCloudCookieState;
            float4x4 _NinthAgeLocalFogWorldToCookieUV;
            float LocalFogCloudTransmission(float3 p)
            {
                if (_NinthAgeLocalFogCloudCookieState.x < 0.5)
                    return saturate(_NinthAgeLocalFogCloudCookieState.y);
                float2 uv = mul(_NinthAgeLocalFogWorldToCookieUV,float4(p,1.0)).xy;
                return saturate(SAMPLE_TEXTURE2D_LOD(_NinthAgeLocalFogCloudCookie,
                    sampler_LinearClamp,uv,0).r);
            }
            float LocalFogPhase(float mu)
            {
                float g=_NinthAgeLocalFogOptics.y;
                float den=max(1.0+g*g-2.0*g*clamp(mu,-1.0,1.0),1e-4);
                return (1.0-g*g)/(den*sqrt(den));
            }
            float3 LocalFogLightSource(Light light,float3 ray)
            {
                return max(light.color,0.0)*max(light.distanceAttenuation,0.0)*
                    saturate(light.shadowAttenuation)*LocalFogPhase(dot(ray,light.direction));
            }
            float4 FragInject(Varyings input):SV_Target
            {
                uint2 n=(uint2)_NinthAgeLocalFogGrid.xy;
                uint2 pixel=(uint2)input.positionCS.xy;
                uint s=pixel.x/n.x+8u*(pixel.y/n.y);
                if(s>=(uint)_NinthAgeLocalFogGrid.z) return 0.0;
                uint2 xy=pixel%n;
                float2 uv=((float2)xy+0.5)/n;
                float3 ray=LocalFogRay(uv);
                float d=0.5*(LocalFogSliceDistance(s)+LocalFogSliceDistance(s+1u));
                float3 p=_NinthAgeLocalFogCamera.xyz+ray*d;
                float sigma=LocalFogExtinction(p,d);
                if(sigma<=1e-6) return 0.0;
                float3 source=max(_NinthAgeLocalFogAmbient.rgb,0.0);
                Light sun=GetMainLight(TransformWorldToShadowCoord(p),p,half4(1,1,1,1));
                source+=LocalFogLightSource(sun,ray)*LocalFogCloudTransmission(p);
            #if USE_CLUSTER_LIGHT_LOOP
                ClusterIterator it=ClusterInit(uv,p,0);
                uint lightIndex;
                [loop] for(uint i=0u;i<8u;++i)
                {
                    if(!ClusterNext(it,lightIndex)) break;
                    lightIndex+=URP_FP_DIRECTIONAL_LIGHTS_COUNT;
                    Light light=GetAdditionalLight(lightIndex,p,half4(1,1,1,1));
                    source+=LocalFogLightSource(light,ray);
                }
            #endif
                source*=saturate(_NinthAgeLocalFogOptics.x);
                return float4(min(max(source,0.0),64.0),sigma);
            }
            ENDHLSL
        }
    }
    Fallback Off
}
