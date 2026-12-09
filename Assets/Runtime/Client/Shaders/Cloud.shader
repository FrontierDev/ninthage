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

        Pass
        {
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag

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

            TEXTURE3D(_CloudBaseNoise);
            SAMPLER(sampler_CloudBaseNoise);
            TEXTURE3D(_CloudDetailNoise);
            SAMPLER(sampler_CloudDetailNoise);

            #include "CloudDensity.hlsl"
            #include "CloudLighting.hlsl"

            bool CloudInterval(float3 origin, float3 direction, float baseY, float topY,
                               float limit, out float enterT, out float exitT)
            {
                enterT = 0.0;
                exitT = limit;
                if (abs(direction.y) < 1e-5)
                    return limit > 0.0 && origin.y > baseY && origin.y < topY;
                float a = (baseY-origin.y)/direction.y;
                float b = (topY-origin.y)/direction.y;
                enterT = max(0.0,min(a,b));
                exitT = min(limit,max(a,b));
                return exitT > enterT;
            }

            float4 Frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                float2 uv = input.positionCS.xy / _ScaledScreenParams.xy;
                float3 origin = GetCameraPositionWS();
                // NDC mid-depth establishes the perspective ray, including over sky.
                float3 mid = ComputeWorldSpacePosition(uv, 0.5, UNITY_MATRIX_I_VP);
                float3 ray = normalize(mid-origin);
                float raw = SampleSceneDepth(uv);
                float limit = clamp(_CloudMaxDistance,100.0,40000.0);
                #if UNITY_REVERSED_Z
                    bool sky = raw <= 1e-6;
                    float ndcDepth = raw;
                #else
                    bool sky = raw >= 1.0-1e-6;
                    float ndcDepth = lerp(UNITY_NEAR_CLIP_VALUE,1.0,raw);
                #endif
                if (!sky)
                {
                    float3 hit = ComputeWorldSpacePosition(uv,ndcDepth,UNITY_MATRIX_I_VP);
                    limit = min(limit,max(0.0,dot(hit-origin,ray)));
                }
                float thickness = clamp(_CloudThickness,1.0,2000.0);
                float scale = clamp(_CloudScale,100.0,10000.0);
                float baseY = _CloudBaseAltitude;
                float enterT,exitT;
                float extinction = lerp(0.003,0.020,saturate(_CloudWaterContent));
                if (_CloudCoverage <= 0.0 ||
                    !CloudInterval(origin,ray,baseY,baseY+thickness,limit,enterT,exitT))
                    return 0.0;
                Light sun = GetMainLight();
                bool publishedSun = _NinthAgeCloudSunLight.w >= 0.5;
                float3 sunDirection = publishedSun ?
                    _NinthAgeCloudSunDirection.xyz : sun.direction;
                float3 sunlight = max(publishedSun ?
                    _NinthAgeCloudSunLight.rgb : sun.color,0.0);
                float windAngle = radians(clamp(_CloudWindDirection,0.0,360.0));
                float2 windDirection = float2(cos(windAngle),sin(windAngle));
                float2 windOffset = windDirection *
                    (_Time.y*clamp(_CloudWindSpeed,0.0,50.0));
                int sampleBudget = 16 * (int)floor(
                    clamp(_CloudPrimarySamples,16.0,64.0)/16.0+0.5);
                float verticalScale = clamp(scale*lerp(0.35,0.15,saturate(_CloudType)),25.0,2000.0);
                float horizontalRate = length(ray.xz)/max(0.04*scale,5.0);
                float verticalRate = abs(ray.y)/max(0.125*verticalScale,5.0);
                float desired = (exitT-enterT)*max(horizontalRate,verticalRate);
                int primarySamples = (int)clamp(ceil(desired),8.0,(float)sampleBudget);
                float dt = (exitT-enterT)/(float)primarySamples;
                float3 stepWS = ray*dt;
                // Screen-pixel-stable interleaved gradient noise; no frame-index flicker yet.
                float jitter = frac(52.9829189*frac(dot(floor(input.positionCS.xy),
                    float2(0.06711056,0.00583715))));
                jitter = clamp(jitter,0.001,0.999);
                float T = 1.0;
                float3 L = 0.0;
                float weightedDistance = 0.0;
                float maxDistance = clamp(_CloudMaxDistance,100.0,40000.0);
                float mu = clamp(dot(ray,sunDirection),-1.0,1.0);
                float phase = CloudDualPhase(mu);
                float multipleStrength = saturate(_CloudMultipleScattering);
                bool hasSunlight = any(sunlight > 0.0);
                bool atmosphereAvailable = _NinthAgeCloudSkyLight.w >= 0.5;
                float3 skyAmbient = max(_NinthAgeCloudSkyLight.rgb,0.0);
                float3 horizonAmbient = max(_NinthAgeCloudHorizonLight.rgb,0.0);
                float3 groundAmbient = max(_NinthAgeCloudGroundLight.rgb,0.0);
                [loop] for (int i=0;i<primarySamples;++i)
                {
                    float t = enterT+(i+jitter)*dt;
                    float3 p = origin+ray*t;
                    float localDensity = CloudDensity(p,baseY,thickness,scale,windOffset,stepWS);
                    float density = localDensity;
                    if (density <= 0.0)
                        continue;
                    float h = saturate((p.y-baseY)/thickness);
                    float tau = 0.0;
                    if (hasSunlight)
                        tau = CloudLightOpticalDepth(p,sunDirection,baseY,thickness,
                                                    scale,windOffset,extinction);
                    float directTransmittance = exp(-tau);
                    float multipleFill = 0.0;
                    if (multipleStrength > 0.0 && hasSunlight)
                    {
                        float diffuse = atmosphereAvailable ?
                            CloudDiffuseTransmission(tau) : exp(-0.25*tau);
                        multipleFill = multipleStrength*max(0.0,diffuse-directTransmittance);
                    }
                    float3 ambientColor = float3(0.76,0.84,1.0);
                    if (atmosphereAvailable)
                        ambientColor = CloudDiffuseAmbient(h,localDensity,thickness,
                            scale,extinction,skyAmbient,horizonAmbient,groundAmbient);
                    float3 source = saturate(_CloudAmbient)*ambientColor
                        + sunlight*(phase*directTransmittance+multipleFill);
                    float a = 1.0-exp(-extinction*density*dt);
                    float contribution = T*a;
                    L += contribution*source;
                    weightedDistance += contribution*t;
                    T *= 1.0-a;
                    if (T < 0.01) break;
                }
                float opacity = 1.0-T;
                if (opacity <= 1e-5)
                    return 0.0;
                float meanDistance = weightedDistance/opacity;
                float f = saturate(meanDistance/maxDistance);
                float entryFraction = saturate(enterT/maxDistance);
                // In-scattered atmosphere reduces distant cloud contrast. The background
                // is already drawn; fade premultiplied RGB and alpha together toward it.
                float visibility = (1.0-smoothstep(0.40,0.95,f)) *
                    (1.0-smoothstep(0.80,1.0,entryFraction));
                return float4(L,opacity)*visibility;
            }
            ENDHLSL
        }
    }
}
