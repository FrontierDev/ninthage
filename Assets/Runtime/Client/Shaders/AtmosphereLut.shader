Shader "Hidden/Ninth Age/Atmosphere LUT"
{
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" }
        ZTest Always
        ZWrite Off
        Cull Off
        Blend Off

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"
        #include "Atmosphere.hlsl"

        #define NA_GROUND_ALBEDO 0.3

        float4 FragTransmittance(Varyings input) : SV_Target
        {
            float r;
            float mu;
            NATransmittanceRMu(input.texcoord,r,mu);
            float tMax = NARaySphere(r,mu,NA_ATMO_TOP);
            tMax = max(tMax,0.0);
            float3 tau = 0.0;
            const int STEPS = 40;
            float dt = tMax/(float)STEPS;
            [loop] for (int i=0;i<STEPS;++i)
            {
                float t = (i+0.5)*dt;
                float ri = sqrt(max(r*r+t*t+2.0*r*mu*t,0.0));
                tau += NAMediumAt(ri).extinction*dt;
            }
            return float4(exp(-tau),1.0);
        }

        // Second-order light and the transfer factor over 64 directions, summed as a geometric
        // series into the light from all higher orders (isotropic phase).
        float4 FragMultiScattering(Varyings input) : SV_Target
        {
            float2 uv = saturate((input.texcoord*NA_MULTI_SIZE-0.5)/(NA_MULTI_SIZE-1.0));
            float sunMu = uv.x*2.0-1.0;
            float r = NA_ATMO_BOTTOM+uv.y*(NA_ATMO_TOP-NA_ATMO_BOTTOM);
            r = clamp(r,NA_ATMO_BOTTOM+0.001,NA_ATMO_TOP-0.001);
            float3 sun = float3(sqrt(saturate(1.0-sunMu*sunMu)),sunMu,0.0);
            float3 L2 = 0.0;
            float3 fms = 0.0;
            const int SQRT_DIRECTIONS = 8;
            const int STEPS = 20;
            const float isotropic = 1.0/(4.0*PI);
            [loop] for (int a=0;a<SQRT_DIRECTIONS;++a)
            {
                [loop] for (int b=0;b<SQRT_DIRECTIONS;++b)
                {
                    float u = (a+0.5)/SQRT_DIRECTIONS;
                    float v = (b+0.5)/SQRT_DIRECTIONS;
                    float cosTheta = 1.0-2.0*v;
                    float sinTheta = sqrt(saturate(1.0-cosTheta*cosTheta));
                    float phi = 2.0*PI*u;
                    float3 dir = float3(sinTheta*cos(phi),cosTheta,sinTheta*sin(phi));
                    float mu = dir.y;
                    float nu = dot(dir,sun);
                    bool ground = NAHitsGround(r,mu);
                    float tMax = ground ? NARaySphere(r,mu,NA_ATMO_BOTTOM) : NARaySphere(r,mu,NA_ATMO_TOP);
                    tMax = max(tMax,0.0);
                    float dt = tMax/(float)STEPS;
                    float3 throughput = 1.0;
                    float3 Ld = 0.0;
                    float3 fd = 0.0;
                    [loop] for (int i=0;i<STEPS;++i)
                    {
                        float t = (i+0.5)*dt;
                        float ri = sqrt(max(r*r+t*t+2.0*r*mu*t,0.0));
                        float sunMuI = clamp((r*sunMu+t*nu)/ri,-1.0,1.0);
                        NAMedium m = NAMediumAt(ri);
                        float3 sampleT = exp(-m.extinction*dt);
                        float3 S = NASampleTransmittance(ri,sunMuI)*m.scattering*isotropic;
                        float3 ext = max(m.extinction,1e-6);
                        Ld += throughput*(S-S*sampleT)/ext;
                        fd += throughput*(m.scattering-m.scattering*sampleT)/ext;
                        throughput *= sampleT;
                    }
                    if (ground)
                    {
                        // Sunlit ground seen at the end of the ray, Lambertian.
                        float rg = NA_ATMO_BOTTOM;
                        float3 p = float3(0.0,r,0.0)+dir*tMax;
                        float3 n = normalize(p);
                        float groundSunMu = dot(n,sun);
                        Ld += throughput*NASampleTransmittance(rg+0.001,groundSunMu)*
                            saturate(groundSunMu)*NA_GROUND_ALBEDO/PI;
                    }
                    L2 += Ld;
                    fms += fd;
                }
            }
            float count = SQRT_DIRECTIONS*SQRT_DIRECTIONS;
            // Each direction covers 4 pi / count steradians; the isotropic phase is 1 / (4 pi).
            L2 /= count;
            fms /= count;
            float3 psi = L2/max(1.0-fms,1e-3);
            return float4(psi,1.0);
        }

        float4 FragSkyView(Varyings input) : SV_Target
        {
            float r = NACameraRadius(_NAAtmosphereCamera.y);
            float viewMu;
            float lightViewCos;
            NASkyViewAngles(input.texcoord,r,viewMu,lightViewCos);
            float sunMu = clamp(_NAAtmosphereSunDirection.y,-1.0,1.0);
            float nu = viewMu*sunMu+sqrt(saturate(1.0-viewMu*viewMu))*
                sqrt(saturate(1.0-sunMu*sunMu))*lightViewCos;
            bool ground = NAHitsGround(r,viewMu);
            float tMax = ground ? NARaySphere(r,viewMu,NA_ATMO_BOTTOM) : NARaySphere(r,viewMu,NA_ATMO_TOP);
            tMax = max(tMax,0.0);
            float3 throughput;
            float3 L = NAIntegrate(r,viewMu,sunMu,nu,tMax,32,true,throughput);
            return float4(L,1.0);
        }

        // Aerial perspective atlas: 32 slices of 32 x 32 side by side. Slice k ends at
        // NA_AP_MAX_KM * ((k + 0.5) / 32)^2 km from the camera.
        float4 FragAerial(Varyings input) : SV_Target
        {
            float2 pixel = input.texcoord*float2(NA_AP_SLICES*NA_AP_SLICES,NA_AP_SLICES);
            float slice = floor(pixel.x/NA_AP_SLICES);
            float2 texel = float2(floor(pixel.x-slice*NA_AP_SLICES),floor(pixel.y));
            float2 screen = texel/(NA_AP_SLICES-1.0);
            float4 mid = mul(_NAAtmosphereInvViewProj,float4(screen*2.0-1.0,0.5,1.0));
            float3 dir = normalize(mid.xyz/mid.w-_NAAtmosphereCamera.xyz);
            float r = NACameraRadius(_NAAtmosphereCamera.y);
            float3 sun = normalize(_NAAtmosphereSunDirection.xyz);
            float mu = dir.y;
            float nu = dot(dir,sun);
            float s = (slice+0.5)/NA_AP_SLICES;
            float tMax = NA_AP_MAX_KM*s*s;
            float tEdge = NAHitsGround(r,mu) ? NARaySphere(r,mu,NA_ATMO_BOTTOM) : NARaySphere(r,mu,NA_ATMO_TOP);
            if (tEdge > 0.0)
                tMax = min(tMax,tEdge);
            int steps = (int)clamp(4.0+slice*0.5,4.0,20.0);
            float3 throughput;
            float3 L = NAIntegrate(r,mu,sun.y,nu,tMax,steps,true,throughput);
            return float4(L,dot(throughput,1.0/3.0));
        }
        ENDHLSL

        Pass
        {
            Name "Transmittance"
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment FragTransmittance
            ENDHLSL
        }
        Pass
        {
            Name "MultiScattering"
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment FragMultiScattering
            ENDHLSL
        }
        Pass
        {
            Name "SkyView"
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment FragSkyView
            ENDHLSL
        }
        Pass
        {
            Name "AerialPerspective"
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment FragAerial
            ENDHLSL
        }
    }
    Fallback Off
}
