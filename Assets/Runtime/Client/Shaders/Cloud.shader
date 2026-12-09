Shader "Ninth Age/Cloud"
{
    Properties
    {
        [Header(Cloud Conditions)]
        _CloudCoverage ("Coverage", Range(0, 1)) = 0.45
        _CloudType ("Cloud Type (0 Cumulus, 1 Stratus)", Range(0, 1)) = 0.5
        _CloudBaseAltitude ("Base Altitude", Float) = 1000
        _CloudThickness ("Thickness", Range(1, 2000)) = 400
        _CloudScale ("Formation Scale", Range(100, 10000)) = 1000
        _CloudWaterContent ("Water Content", Range(0, 1)) = 0.29411765
        _CloudWindDirection ("Wind Direction (degrees)", Range(0, 360)) = 0
        _CloudWindSpeed ("Wind Speed", Range(0, 50)) = 8

        [Header(Renderer Calibration)]
        _CloudAmbient ("Cloud Ambient", Range(0, 1)) = 0.35
        _CloudMultipleScattering ("Multiple Scattering Fill", Range(0, 1)) = 0.60
        _CloudDensityTransitionWidth ("Density Transition Width", Range(0.02, 0.3)) = 0.08

        [Header(Rendering Quality)]
        [Enum(Low,16,Medium,32,High,48,Ultra,64)]
        _CloudPrimarySamples ("Primary Raymarch Samples", Float) = 32
        _CloudMaxDistance ("Cloud Max Distance", Range(100, 40000)) = 20000
        _CloudLightMaxDistance ("Light March Max Distance", Range(100, 8000)) = 2000

        [HideInInspector] _CloudBaseNoise ("Base Shape Noise", 3D) = "" {}
        [HideInInspector] _CloudDetailNoise ("Detail Erosion Noise", 3D) = "" {}
    }

    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" }
        ZTest Always
        ZWrite Off
        Cull Off
        Blend One OneMinusSrcAlpha
        ColorMask RGB

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
        #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"

        CBUFFER_START(UnityPerMaterial)
            float _CloudBaseAltitude;
            float _CloudThickness;
            float _CloudCoverage;
            float _CloudWaterContent;
            float _CloudScale;
            float _CloudWindSpeed;
            float _CloudWindDirection;
            float _CloudMaxDistance;
            float _CloudAmbient;
            float _CloudDensityTransitionWidth;
            float _CloudType;
            float _CloudLightMaxDistance;
            float _CloudMultipleScattering;
            float _CloudPrimarySamples;
        CBUFFER_END

        float4 _NinthAgeCloudSkyLight;
        float4 _NinthAgeCloudHorizonLight;
        float4 _NinthAgeCloudGroundLight;
        float4 _NinthAgeCloudSunLight;
        float4 _NinthAgeCloudSunDirection;
        float4 _NinthAgeCloudFullSize;

        TEXTURE3D(_CloudBaseNoise);
        SAMPLER(sampler_CloudBaseNoise);
        TEXTURE3D(_CloudDetailNoise);
        SAMPLER(sampler_CloudDetailNoise);
        TEXTURE2D(_NinthAgeCloudHalfColor);
        TEXTURE2D(_NinthAgeCloudHalfMeta);

        #include "CloudDensity.hlsl"
        #include "CloudLighting.hlsl"
        #include "CloudRaymarch.hlsl"

        float4 FragFull(Varyings input) : SV_Target
        {
            UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
            float2 uv = input.positionCS.xy/_ScaledScreenParams.xy;
            return TraceCloud(uv,input.positionCS.xy,SampleSceneDepth(uv)).color;
        }

        struct CloudTraceOutput
        {
            float4 color : SV_Target0;
            float2 meta : SV_Target1;
        };

        CloudTraceOutput FragHalf(Varyings input)
        {
            UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
            uint2 size = (uint2)_NinthAgeCloudFullSize.xy;
            uint2 fullPixel = min((uint2)input.positionCS.xy*2u,size-1u);
            float2 pixel = (float2)fullPixel+0.5;
            float2 uv = pixel*_NinthAgeCloudFullSize.zw;
            float raw = LoadSceneDepth(fullPixel);
            CloudResult r = TraceCloud(uv,pixel,raw);
            CloudTraceOutput o;
            o.color = r.color;
            o.meta = float2(raw,r.meanDistance);
            return o;
        }

        bool CloudDepthSky(float raw)
        {
        #if UNITY_REVERSED_Z
            return raw <= 1e-6;
        #else
            return raw >= 1.0-1e-6;
        #endif
        }

        bool CloudDepthCompatible(float a, float b)
        {
            bool skyA = CloudDepthSky(a);
            bool skyB = CloudDepthSky(b);
            if (skyA || skyB) return skyA && skyB;
            float za = LinearEyeDepth(a,_ZBufferParams);
            float zb = LinearEyeDepth(b,_ZBufferParams);
            return abs(za-zb) <= max(0.5,0.01*min(za,zb));
        }

        float4 FragComposite(Varyings input) : SV_Target
        {
            UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
            int2 size = (int2)_NinthAgeCloudFullSize.xy;
            int2 hpSize = (size+1)/2;
            int2 pixel = min((int2)input.positionCS.xy,size-1);
            float raw = LoadSceneDepth((uint2)pixel);
            float2 grid = (float2)pixel*0.5;
            int2 cell = (int2)floor(grid);
            float2 f = frac(grid);
            float4 sum = 0.0;
            float total = 0.0;
            [unroll] for (int j=0;j<2;++j)
            [unroll] for (int i=0;i<2;++i)
            {
                int2 q = clamp(cell+int2(i,j),int2(0,0),hpSize-1);
                float weight = (i==0 ? 1.0-f.x : f.x)*
                               (j==0 ? 1.0-f.y : f.y);
                if (weight <= 0.0) continue;
                float2 meta = LOAD_TEXTURE2D(_NinthAgeCloudHalfMeta,q).rg;
                if (!CloudDepthCompatible(raw,meta.x)) continue;
                sum += weight*LOAD_TEXTURE2D(_NinthAgeCloudHalfColor,q);
                total += weight;
            }
            if (total > 1e-5) return sum/total;
            // Explicit edge-quality path: trace exact full-resolution depth
            // when no low-resolution sample represents this receiver.
            float2 p = (float2)pixel+0.5;
            return TraceCloud(p*_NinthAgeCloudFullSize.zw,p,raw).color;
        }
        ENDHLSL

        Pass
        {
            Name "CloudFull"
            ZTest Always
            ZWrite Off
            Cull Off
            Blend One OneMinusSrcAlpha
            ColorMask RGB
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment FragFull
            ENDHLSL
        }

        Pass
        {
            Name "CloudHalfTrace"
            ZTest Always
            ZWrite Off
            Cull Off
            Blend Off
            ColorMask RGBA
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment FragHalf
            ENDHLSL
        }

        Pass
        {
            Name "CloudComposite"
            ZTest Always
            ZWrite Off
            Cull Off
            Blend One OneMinusSrcAlpha
            ColorMask RGB
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment FragComposite
            ENDHLSL
        }
    }
}
