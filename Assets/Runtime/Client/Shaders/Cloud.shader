Shader "Ninth Age/Cloud"
{
    Properties
    {
        _CloudBaseAltitude ("Cloud Base Altitude", Float) = 1000
        _CloudThickness ("Cloud Thickness", Range(1, 2000)) = 400
        _CloudCoverage ("Cloud Coverage", Range(0, 1)) = 0.45
        _CloudExtinction ("Cloud Extinction", Range(0, 0.03)) = 0.008
        _CloudScale ("Horizontal Shape Scale", Range(100, 10000)) = 1000
        _CloudWindSpeed ("Cloud Wind Speed", Range(0, 50)) = 8
        _CloudMaxDistance ("Cloud Max Distance", Range(100, 40000)) = 20000
        _CloudAmbient ("Cloud Ambient", Range(0, 1)) = 0.35
        _CloudBaseNoise ("Base Shape Noise", 3D) = "" {}
        _CloudDetailNoise ("Detail Erosion Noise", 3D) = "" {}
        _CloudDetailScale ("Detail Scale", Range(10, 2000)) = 80
        _CloudVerticalScale ("Vertical Shape Scale", Range(25, 2000)) = 250
        _CloudHeightVariation ("Cloud Height Variation", Range(0, 1)) = 0.6
        _CloudDensityTransitionWidth ("Density Transition Width", Range(0.02, 0.3)) = 0.08
        _CloudBillowingStrength ("Billowing Strength", Range(0, 1)) = 0.6
        _CloudErosionStrength ("Erosion Strength", Range(0, 1)) = 0.3
        _CloudType ("Cloud Type (0 Cumulus, 1 Stratus)", Range(0, 1)) = 0.5
        _CloudBaseSoftness ("Base Softness", Range(0.02, 0.5)) = 0.1
        _CloudTopSoftness ("Top Softness", Range(0.02, 0.7)) = 0.3
        _CloudSelfShadowStrength ("Self Shadow Strength", Range(0, 1)) = 1
        _CloudLightMaxDistance ("Light March Max Distance", Range(100, 8000)) = 2000
        _CloudScatteringBlend ("Scattering Blend", Range(0, 1)) = 1
        _CloudForwardAnisotropy ("Forward Anisotropy", Range(0, 0.85)) = 0.6
        _CloudBackwardAnisotropy ("Backward Anisotropy", Range(0, 0.6)) = 0.25
        _CloudForwardWeight ("Forward Lobe Weight", Range(0, 1)) = 0.65
        _CloudPhaseGain ("Phase Gain", Range(0, 2)) = 0.75
        _CloudMultipleScattering ("Multiple Scattering Fill", Range(0, 1)) = 0.35
        [Enum(Low,16,Medium,32,High,48,Ultra,64)]
        _CloudPrimarySamples ("Primary Raymarch Samples", Float) = 32
        _CloudAtmosphereCoupling ("Atmosphere Coupling", Range(0, 1)) = 1
        _CloudUndersideAmbient ("Underside Ambient", Range(0, 1)) = 0.35
        _CloudUndersideMultipleScattering ("Underside Multiple Scattering", Range(0, 1)) = 0.2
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
                float _CloudExtinction;
                float _CloudScale;
                float _CloudWindSpeed;
                float _CloudMaxDistance;
                float _CloudAmbient;
                float _CloudDetailScale;
                float _CloudVerticalScale;
                float _CloudHeightVariation;
                float _CloudDensityTransitionWidth;
                float _CloudBillowingStrength;
                float _CloudErosionStrength;
                float _CloudType;
                float _CloudBaseSoftness;
                float _CloudTopSoftness;
                float _CloudSelfShadowStrength;
                float _CloudLightMaxDistance;
                float _CloudScatteringBlend;
                float _CloudForwardAnisotropy;
                float _CloudBackwardAnisotropy;
                float _CloudForwardWeight;
                float _CloudPhaseGain;
                float _CloudMultipleScattering;
                float _CloudPrimarySamples;
                float _CloudAtmosphereCoupling;
                float _CloudUndersideAmbient;
                float _CloudUndersideMultipleScattering;
            CBUFFER_END

            float4 _NinthAgeCloudSkyLight;
            float4 _NinthAgeCloudHorizonLight;
            float4 _NinthAgeCloudGroundLight;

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
                float extinction = clamp(_CloudExtinction,0.0,0.03);
                if (_CloudCoverage <= 0.0 || extinction <= 0.0 ||
                    !CloudInterval(origin,ray,baseY,baseY+thickness,limit,enterT,exitT))
                    return 0.0;
                Light sun = GetMainLight();
                float3 sunDirection = sun.direction;
                float3 sunlight = max(sun.color,0.0);
                float windOffset = _Time.y*clamp(_CloudWindSpeed,0.0,50.0);
                int primarySamples = 16 * (int)floor(
                    clamp(_CloudPrimarySamples,16.0,64.0)/16.0+0.5);
                float dt = (exitT-enterT)/(float)primarySamples;
                float3 stepWS = ray*dt;
                float T = 1.0;
                float3 L = 0.0;
                float maxDistance = clamp(_CloudMaxDistance,100.0,40000.0);
                float mu = clamp(dot(ray,sunDirection),-1.0,1.0);
                float legacyPhase = 0.45+0.55*pow(saturate(mu),8.0);
                float scatteringBlend = saturate(_CloudScatteringBlend);
                float phase = legacyPhase;
                if (scatteringBlend > 0.0)
                    phase = lerp(legacyPhase,CloudDualPhase(mu),scatteringBlend);
                float multipleStrength = saturate(_CloudMultipleScattering)*scatteringBlend;
                float shadowStrength = saturate(_CloudSelfShadowStrength);
                bool hasSunlight = any(sunlight > 0.0);
                float coupling = saturate(_CloudAtmosphereCoupling) *
                    step(0.5,_NinthAgeCloudSkyLight.w);
                float undersideAmbient = saturate(_CloudUndersideAmbient);
                float undersideMultiple = saturate(_CloudUndersideMultipleScattering);
                float lowSun = lerp(0.35,1.0,sqrt(saturate(sunDirection.y)));
                float3 skyAmbient = max(_NinthAgeCloudSkyLight.rgb,0.0);
                float3 horizonAmbient = max(_NinthAgeCloudHorizonLight.rgb,0.0);
                float3 groundAmbient = max(_NinthAgeCloudGroundLight.rgb,0.0);
                [loop] for (int i=0;i<primarySamples;++i)
                {
                    float t = enterT+(i+0.5)*dt;
                    float3 p = origin+ray*t;
                    float localDensity = CloudDensity(p,baseY,thickness,scale,windOffset,stepWS);
                    float density = localDensity *
                        (1.0-smoothstep(0.75*maxDistance,maxDistance,t));
                    if (density <= 0.0)
                        continue;
                    float h = saturate((p.y-baseY)/thickness);
                    float tau = 0.0;
                    if (shadowStrength > 0.0 && hasSunlight)
                        tau = CloudLightOpticalDepth(p,sunDirection,baseY,thickness,
                                                    scale,windOffset,extinction);
                    float directTransmittance = exp(-tau);
                    float direct = lerp(lerp(0.15,1.0,h),
                                        directTransmittance,shadowStrength);
                    float multipleFill = 0.0;
                    if (multipleStrength > 0.0 && shadowStrength > 0.0 && hasSunlight)
                    {
                        // Deliberately approximate broad, weakly attenuated in-scattering.
                        // Difference vanishes for tau=0, remains nonnegative and tends to zero
                        // for very large tau. No extra light-density samples.
                        multipleFill = multipleStrength*shadowStrength *
                            max(0.0,exp(-0.25*tau)-directTransmittance);
                    }
                    float3 ambientColor = float3(0.76,0.84,1.0);
                    if (coupling > 0.0)
                    {
                        // Height proxy for upper-hemisphere exposure, not a surface normal.
                        float upperExposure = smoothstep(0.15,0.85,h);
                        float lowerExposure = 1.0-upperExposure;
                        float horizonWeight = 0.30*4.0*h*(1.0-h);
                        float occupied = saturate(localDensity);

                        float3 atmosphereAmbient = lerp(groundAmbient*undersideAmbient,
                                                        skyAmbient,upperExposure);
                        atmosphereAmbient = lerp(atmosphereAmbient,horizonAmbient,horizonWeight);
                        atmosphereAmbient *= 1.0-0.60*occupied*lowerExposure;
                        ambientColor = lerp(ambientColor,atmosphereAmbient,coupling);

                        // Dense lower regions receive less of the approximate diffuse solar fill.
                        // Upper regions retain the original fill; direct solar extinction is unchanged.
                        float bottomFill = undersideMultiple*lowSun*lerp(1.0,0.5,occupied);
                        float fillScale = lerp(bottomFill,1.0,upperExposure);
                        multipleFill *= lerp(1.0,fillScale,coupling);
                    }
                    float3 source = saturate(_CloudAmbient)*ambientColor
                        + sunlight*(phase*direct+multipleFill);
                    float a = 1.0-exp(-extinction*density*dt);
                    L += T*a*source;
                    T *= 1.0-a;
                    if (T < 0.01) break;
                }
                return float4(L,1.0-T);
            }
            ENDHLSL
        }
    }
}
