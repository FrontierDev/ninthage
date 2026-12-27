Shader "Ninth Age/Cloud"
{
    Properties
    {
        [Header(Cloud Conditions)]
        _CloudCoverage ("Coverage", Range(0, 1)) = 0.45
        _CloudType ("Cloud Type (0 Towering Cumulus, 1 Stratus)", Range(0, 1)) = 0.5
        _CloudBaseAltitude ("Base Altitude", Float) = 1000
        _CloudThickness ("Thickness", Range(1, 8000)) = 400
        _CloudScale ("Formation Scale", Range(100, 10000)) = 1000
        _CloudWaterContent ("Water Content", Range(0, 1)) = 0.29411765
        _CloudWindDirection ("Wind Direction (degrees)", Range(0, 360)) = 0
        _CloudWindSpeed ("Wind Speed", Range(0, 50)) = 8
        _CloudCoverageVariation ("Coverage Variation", Range(0, 1)) = 0.35
        _CloudTypeVariation ("Cloud Type Variation", Range(0, 1)) = 0.3
        _CloudWeatherScale ("Weather Pattern Size (m)", Range(2000, 100000)) = 24000

        [Header(Middle Cloud Layer)]
        _CloudMiddleGeometry ("Middle: base m, thickness m, scale m, type", Vector) = (1500,250,1400,0.7)
        _CloudMiddleWeather ("Middle: coverage, water, wind deg, wind m/s", Vector) = (0,0.12,210,12)
        [Header(High Cloud Layer)]
        _CloudHighGeometry ("High: base m, thickness m, scale m, type", Vector) = (2000,150,1800,1)
        _CloudHighWeather ("High: coverage, water, wind deg, wind m/s", Vector) = (0,0.1,260,25)

        [Header(Renderer Calibration)]
        _CloudAmbient ("Sky Light Scale (1 = path traced)", Range(0, 2)) = 1
        _CloudMultipleScattering ("Sun Multiple Scattering Scale (1 = path traced)", Range(0, 2)) = 1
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
            float _CloudCoverageVariation;
            float _CloudTypeVariation;
            float _CloudWeatherScale;
            float4 _CloudMiddleGeometry;
            float4 _CloudMiddleWeather;
            float4 _CloudHighGeometry;
            float4 _CloudHighWeather;
        CBUFFER_END

        float4 _NinthAgeCloudGroundLight;
        float4 _NinthAgeCloudSunLight;
        float4 _NinthAgeCloudSunDirection;
        float4 _NinthAgeCloudFullSize;
        float4 _NinthAgeCloudFrame;
        float _NinthAgeCloudHistoryValid;
        float4x4 _NinthAgeCloudPreviousVP;
        float4 _NinthAgeCloudPreviousCamera;
        float4 _NinthAgeCloudCookieCenter;
        float4 _NinthAgeCloudCookieRight;
        float4 _NinthAgeCloudCookieUp;
        float4 _NinthAgeCloudCookieSun;
        float4 _NinthAgeCloudCookieFrame;
        // The terrain's height round the camera for the cloud shadow cookie: x, y the corner (world x, z), z size (m),
        // w 1 when filled. Heights below -9000 mean no terrain there.
        float4 _NAGroundHeightRect;

        TEXTURE3D(_CloudBaseNoise);
        SAMPLER(sampler_CloudBaseNoise);
        TEXTURE2D(_NAGroundHeight);
        SAMPLER(sampler_NAGroundHeight);
        TEXTURE3D(_CloudDetailNoise);
        SAMPLER(sampler_CloudDetailNoise);
        TEXTURE2D(_NinthAgeCloudHalfColor);
        TEXTURE2D(_NinthAgeCloudHalfMeta);
        TEXTURE2D(_NinthAgeCloudPreviousColor);
        TEXTURE2D(_NinthAgeCloudPreviousMeta);
        TEXTURE2D(_NinthAgeCloudTransmissionSource);

        #include "AtmosphericPerspective.hlsl"
        #include "CloudLayers.hlsl"
        #include "CloudDensity.hlsl"
        #include "CloudLighting.hlsl"
        #include "CloudRaymarch.hlsl"

        float4 NinthAgeFogCloud(float4 cloud,float meanDistance,float2 uv)
        {
            if (cloud.a <= 1e-5 || meanDistance <= 0.0)
                return cloud;
            float3 origin = GetCameraPositionWS();
            float3 mid = ComputeWorldSpacePosition(uv,0.5,UNITY_MATRIX_I_VP);
            float3 ray = normalize(mid-origin);
            // Lightning lights the cloud round the strike. It is added here, at full resolution after
            // the temporal pass, so a flash shows on the frame it happens and leaves no trail.
            if (NAWeatherActive())
                cloud.rgb += cloud.a*NAWeatherFlashGlow(origin+ray*meanDistance);
            if (!NinthAgeAtmosphereOwned() || _NinthAgeAtmosphericFog.z < 0.5 ||
                _NinthAgeAtmosphericFog.x <= 0.0)
                return cloud;
            float transmission;
            float3 atmosphere;
            NinthAgeAtmosphericPerspective(origin,origin+ray*meanDistance,
                transmission,atmosphere);
            // Preserve premultiplied alpha. Only the covered portion receives
            // foreground airlight; the background already includes its own fog.
            cloud.rgb = transmission*cloud.rgb +
                cloud.a*(1.0-transmission)*atmosphere;
            return cloud;
        }

        float4 FragFull(Varyings input) : SV_Target
        {
            UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
            float2 uv = input.positionCS.xy/_ScaledScreenParams.xy;
            CloudResult r = TraceCloud(uv,input.positionCS.xy,SampleSceneDepth(uv),_Time.y,0.0);
            return NinthAgeFogCloud(r.color,r.meanDistance,uv);
        }

        struct CloudTraceOutput
        {
            float4 color : SV_Target0;
            float4 meta : SV_Target1;
        };

        CloudTraceOutput FragHalf(Varyings input)
        {
            UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
            uint2 size = (uint2)_NinthAgeCloudFullSize.xy;
            uint2 fullPixel = min((uint2)input.positionCS.xy*2u,size-1u);
            float2 pixel = (float2)fullPixel+0.5;
            float2 uv = pixel*_NinthAgeCloudFullSize.zw;
            float raw = LoadSceneDepth(fullPixel);
            CloudResult r = TraceCloud(uv,pixel,raw,
                _NinthAgeCloudFrame.z >= 0.5 ? _NinthAgeCloudFrame.x : _Time.y,
                _NinthAgeCloudFrame.z >= 0.5 ? _NinthAgeCloudFrame.y : 0.0);
            CloudTraceOutput o;
            o.color = r.color;
            o.meta = float4(raw,r.meanDistance,(float)r.layerMask,0.0);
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
            float distanceSum = 0.0;
            float distanceWeight = 0.0;
            [unroll] for (int j=0;j<2;++j)
            [unroll] for (int i=0;i<2;++i)
            {
                int2 q = clamp(cell+int2(i,j),int2(0,0),hpSize-1);
                float weight = (i==0 ? 1.0-f.x : f.x)*
                               (j==0 ? 1.0-f.y : f.y);
                if (weight <= 0.0) continue;
                float2 meta = LOAD_TEXTURE2D(_NinthAgeCloudHalfMeta,q).rg;
                if (!CloudDepthCompatible(raw,meta.x)) continue;
                float4 c = LOAD_TEXTURE2D(_NinthAgeCloudHalfColor,q);
                sum += weight*c;
                if (c.a > 1e-5 && meta.y > 0.0)
                {
                    float dw = weight*c.a;
                    distanceSum += dw*meta.y;
                    distanceWeight += dw;
                }
                total += weight;
            }
            float2 p = (float2)pixel+0.5;
            float2 uv = p*_NinthAgeCloudFullSize.zw;
            if (total > 1e-5)
            {
                float meanDistance = distanceWeight > 1e-5 ?
                    distanceSum/distanceWeight : 0.0;
                return NinthAgeFogCloud(sum/total,meanDistance,uv);
            }
            // Explicit edge-quality path: trace exact full-resolution depth
            // when no low-resolution sample represents this receiver.
            CloudResult r = TraceCloud(uv,p,raw,
                _NinthAgeCloudFrame.z >= 0.5 ? _NinthAgeCloudFrame.x : _Time.y,
                _NinthAgeCloudFrame.z >= 0.5 ? _NinthAgeCloudFrame.y : 0.0);
            return NinthAgeFogCloud(r.color,r.meanDistance,uv);
        }

        CloudTraceOutput FragTemporal(Varyings input)
        {
            UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
            int2 size = (int2)_NinthAgeCloudFullSize.xy;
            int2 hpSize = (size+1)/2;
            int2 q = min((int2)input.positionCS.xy,hpSize-1);
            CloudTraceOutput o;
            o.color = LOAD_TEXTURE2D(_NinthAgeCloudHalfColor,q);
            o.meta = LOAD_TEXTURE2D(_NinthAgeCloudHalfMeta,q).rgba;
            if (_NinthAgeCloudHistoryValid < 0.5 ||
                _NinthAgeCloudFrame.z < 0.5 ||
                !CloudDepthSky(o.meta.x) || o.color.a <= 0.001 ||
                o.meta.y <= 0.0)
                return o;

            uint mask = (uint)o.meta.z;
            if (mask!=1u && mask!=2u && mask!=4u) return o;
            uint slot = mask==1u ? 0u : mask==2u ? 1u : 2u;
            CloudLayer layers[3];
            LoadCloudLayers(layers);
            CloudLayer l = layers[slot];
            if (l.coverage<=0.0) return o;
            float3 velocity = float3(l.windDirection.x,0,l.windDirection.y)*l.windSpeed;
            int2 fullPixel = min(q*2,size-1);
            float2 uv = ((float2)fullPixel+0.5)*_NinthAgeCloudFullSize.zw;
            float3 origin = GetCameraPositionWS();
            float3 mid = ComputeWorldSpacePosition(uv,0.5,UNITY_MATRIX_I_VP);
            float3 ray = normalize(mid-origin);
            float3 p = origin+ray*o.meta.y;
            float3 previousPoint = p-velocity*
                (_NinthAgeCloudFrame.x-_NinthAgeCloudFrame.w);
            float4 clip = mul(_NinthAgeCloudPreviousVP,float4(previousPoint,1.0));
            if (clip.w <= 1e-5) return o;
            float2 previousUv = ComputeNormalizedDeviceCoordinates(previousPoint,
                _NinthAgeCloudPreviousVP);
            if (any(previousUv < 0.0) || any(previousUv >= 1.0)) return o;
            float2 previousGrid = (previousUv*_NinthAgeCloudFullSize.xy-0.5)*0.5;
            int2 prev = clamp((int2)floor(previousGrid+0.5),int2(0,0),hpSize-1);
            float4 pm = LOAD_TEXTURE2D(_NinthAgeCloudPreviousMeta,prev).rgba;
            float4 pc = LOAD_TEXTURE2D(_NinthAgeCloudPreviousColor,prev);
            float expected = length(previousPoint-_NinthAgeCloudPreviousCamera.xyz);
            if (!CloudDepthSky(pm.x) || pc.a <= 0.001 || pm.y <= 0.0 || pm.z != o.meta.z ||
                abs(pm.y-expected) > max(50.0,0.10*expected) ||
                abs(pc.a-o.color.a) > 0.35)
                return o;

            float4 lo = o.color;
            float4 hi = o.color;
            [unroll] for (int j=-1;j<=1;++j)
            [unroll] for (int i=-1;i<=1;++i)
            {
                int2 s = clamp(q+int2(i,j),int2(0,0),hpSize-1);
                float4 m = LOAD_TEXTURE2D(_NinthAgeCloudHalfMeta,s).rgba;
                if (!CloudDepthSky(m.x) || m.z != o.meta.z) continue;
                float4 c = LOAD_TEXTURE2D(_NinthAgeCloudHalfColor,s);
                lo = min(lo,c);
                hi = max(hi,c);
            }
            o.color = lerp(o.color,clamp(pc,lo,hi),0.80);
            // Keep current-frame depth and representative distance, never blend depth.
            return o;
        }

        int CloudCookieSamples(CloudLayer l,float3 sunDirection)
        {
            if (l.coverage <= 0.0) return 0;
            float path = l.thickness/sunDirection.y;
            float horizontalRate = length(sunDirection.xz)/max(0.125*l.scale,10.0);
            float verticalRate = sunDirection.y/max(0.25*CloudVerticalScale(l),10.0);
            return (int)clamp(ceil(path*max(horizontalRate,verticalRate)),8.0,64.0);
        }

        // The terrain's height at a place, or a fallback outside the filled area or where there is no terrain.
        float NACookieGroundAt(float2 xz, float fallback)
        {
            float2 uv = (xz-_NAGroundHeightRect.xy)/max(_NAGroundHeightRect.z,1.0);
            if (_NAGroundHeightRect.w < 0.5 || any(uv < 0.0) || any(uv > 1.0))
                return fallback;
            float h = SAMPLE_TEXTURE2D_LOD(_NAGroundHeight,sampler_NAGroundHeight,uv,0.0).r;
            return h < -9000.0 ? fallback : h;
        }

        // Where a cookie texel's line towards the sun meets the ground: two steps from a first guess.
        float NACookieGround(float3 plane, float3 sunDirection, float guess)
        {
            float3 p = plane+sunDirection*((guess-plane.y)/sunDirection.y);
            float h = NACookieGroundAt(p.xz,guess);
            p = plane+sunDirection*((h-plane.y)/sunDirection.y);
            return NACookieGroundAt(p.xz,h);
        }

        float4 FragCloudShadowCookie(Varyings input) : SV_Target
        {
            float2 uv = input.positionCS.xy/_NinthAgeCloudCookieFrame.yz;
            float meanT = saturate(_NinthAgeCloudCookieSun.w);
            float3 sunDirection = normalize(_NinthAgeCloudCookieSun.xyz);
            CloudLayer layers[3];
            LoadCloudLayers(layers);
            if (layers[0].coverage <= 0.0 && layers[1].coverage <= 0.0 &&
                layers[2].coverage <= 0.0)
                return 1.0;
            if (sunDirection.y <= 0.05)
                return float4(meanT,meanT,meanT,1.0);

            float3 plane = _NinthAgeCloudCookieCenter.xyz +
                (uv.x-0.5)*_NinthAgeCloudCookieRight.xyz +
                (uv.y-0.5)*_NinthAgeCloudCookieUp.xyz;
            int3 desired = int3(CloudCookieSamples(layers[0],sunDirection),
                CloudCookieSamples(layers[1],sunDirection),
                CloudCookieSamples(layers[2],sunDirection));
            int3 counts = AllocateCloudSamples(desired,64,8);
            // Cloud below the ground this texel lands on casts no shadow on it, so peaks above the deck are in sun and the
            // valleys under it are shaded. Without the height map, cloud below w (the camera's ground) is left out.
            float shadowFloor = _NAGroundHeightRect.w >= 0.5 ?
                NACookieGround(plane,sunDirection,_NinthAgeCloudCookieCenter.w) : _NinthAgeCloudCookieCenter.w;
            float tau = 0.0;
            [loop] for (int j=0;j<3;++j)
            {
                if (counts[j] <= 0) continue;
                CloudLayer l = layers[j];
                if (l.baseY+l.thickness <= shadowFloor) continue;
                float start = max(l.baseY,shadowFloor);
                float3 p = plane+sunDirection*((start-plane.y)/sunDirection.y);
                tau += CloudGroundShadowOpticalDepth(p,sunDirection,l,
                    CloudWindOffset(l,_NinthAgeCloudCookieFrame.x),counts[j]);
                if (tau >= 20.0) break;
            }
            float localT = exp(-min(tau,20.0));
            float sunWeight = smoothstep(0.05,0.20,sunDirection.y);
            float2 edge = abs(uv*2.0-1.0);
            float edgeWeight = 1.0-smoothstep(0.80,0.98,max(edge.x,edge.y));
            float transmission = lerp(meanT,localT,sunWeight*edgeWeight);
            return float4(transmission,transmission,transmission,1.0);
        }

        float4 FragCloudTransmissionReduction(Varyings input) : SV_Target
        {
            // 8x8 destinations; each covers 24x24 source pixels.
            // 32..223 inclusive is entirely inside the non-faded central region.
            int2 block = (int2)input.positionCS.xy;
            int2 first = 32 + block*24;
            float sum = 0.0;
            [loop] for (int y=0;y<24;++y)
            [loop] for (int x=0;x<24;++x)
                sum += LOAD_TEXTURE2D(_NinthAgeCloudTransmissionSource,
                    first+int2(x,y)).r;
            float meanT = saturate(sum*(1.0/576.0));
            return float4(meanT,meanT,meanT,1.0);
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

        Pass
        {
            Name "CloudTemporal"
            ZTest Always
            ZWrite Off
            Cull Off
            Blend Off
            ColorMask RGBA
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment FragTemporal
            ENDHLSL
        }

        Pass
        {
            Name "CloudShadowCookie"
            ZTest Always
            ZWrite Off
            Cull Off
            Blend Off
            ColorMask RGBA
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment FragCloudShadowCookie
            ENDHLSL
        }

        Pass
        {
            Name "CloudTransmissionReduction"
            ZTest Always
            ZWrite Off
            Cull Off
            Blend Off
            ColorMask RGBA
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment FragCloudTransmissionReduction
            ENDHLSL
        }
    }
}
