Shader "Ninth Age/Sky"
{
    Properties
    {
        _ZenithColor ("Zenith Color", Color) = (0.32156863, 0.49019608, 0.68627451, 1)
        _HorizonColor ("Horizon Color", Color) = (0.75294118, 0.8, 0.82745098, 1)
        _GroundColor ("Ground Color", Color) = (0.46666667, 0.49411765, 0.43921569, 1)
        _SunColor ("Sun Color", Color) = (1, 0.94117647, 0.83921569, 1)
        _SunGlowColor ("Sun Glow Color", Color) = (1, 0.88235294, 0.68235294, 1)
        _SunDirection ("Sun Direction", Vector) = (0.5416752, 0.6427876, -0.5416752, 0)
        _SunDiameter ("Sun Diameter", Range(0.1, 5)) = 0.53
        _SunDiskIntensity ("Sun Disk Intensity", Range(0, 32)) = 8
        _SunGlowIntensity ("Sun Glow Intensity", Range(0, 2)) = 0.35
        _AtmosphereFalloff ("Atmosphere Falloff", Range(0.1, 4)) = 0.65
        _HorizonHaze ("Horizon Haze", Range(0, 1)) = 0.35
        _ScatteringBlend ("Scattering Blend", Range(0, 1)) = 1
        _RayleighStrength ("Rayleigh Strength", Range(0, 3)) = 1
        _MieStrength ("Mie Strength", Range(0, 4)) = 1
        _MieAnisotropy ("Mie Anisotropy", Range(0, 0.9)) = 0.76
        _AtmosphereExposure ("Atmosphere Exposure", Range(0, 32)) = 12
    }

    SubShader
    {
        Tags { "Queue"="Background" "RenderType"="Background" "PreviewType"="Skybox" "RenderPipeline"="UniversalPipeline" }
        Cull Off
        ZWrite Off
        ZTest LEqual

        Pass
        {
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Atmosphere.hlsl"
            #include "Weather.hlsl"
            #include "NightSky.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float4 _ZenithColor;
                float4 _HorizonColor;
                float4 _GroundColor;
                float4 _SunColor;
                float4 _SunGlowColor;
                float4 _SunDirection;
                float _SunDiameter;
                float _SunDiskIntensity;
                float _SunGlowIntensity;
                float _AtmosphereFalloff;
                float _HorizonHaze;
                float _ScatteringBlend;
                float _RayleighStrength;
                float _MieStrength;
                float _MieAnisotropy;
                float _AtmosphereExposure;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };
            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 direction : TEXCOORD0;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings Vert(Attributes input)
            {
                Varyings output = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                output.direction = input.positionOS.xyz;
                return output;
            }

            float AirMass(float upCos)
            {
                float u = saturate(upCos);
                float elevation = degrees(asin(u));
                return rcp(u + 0.50572 * pow(elevation + 6.07995, -1.6364));
            }

            float3 IntegratedColumn(float viewMass, float sunMass, float3 tau)
            {
                // Integral over a common normalized vertical column x in [0,1].
                // exp(-tau * (viewMass*x + sunMass*(1-x))) integrated analytically.
                float3 delta = tau * abs(viewMass - sunMass);
                float3 factor = (1.0 - exp(-delta)) / max(delta, 0.001);
                factor = lerp(1.0 - 0.5 * delta, factor, step(0.001, delta));
                return viewMass * exp(-tau * min(viewMass, sunMass)) * factor;
            }

            float3 AtmosphereRadiance(float3 d, float3 s, float3 gradient,
                                      float disk, float visibility)
            {
                float rayStrength = clamp(_RayleighStrength, 0.0, 3.0);
                float mieStrength = clamp(_MieStrength, 0.0, 4.0);
                float g = clamp(_MieAnisotropy, 0.0, 0.9);
                float3 ray = float3(0.0464, 0.1085, 0.2648) * rayStrength;
                float mie = 0.018 * mieStrength;
                float3 tau = ray + 0.022 * mieStrength;
                float viewMass = AirMass(d.y);
                float sunMass = AirMass(s.y);
                float mu = clamp(dot(d, s), -1.0, 1.0);
                float phaseR = 0.05968310366 * (1.0 + mu * mu);
                float denom = max(1.0 + g*g - 2.0*g*mu, 0.01);
                float phaseM = 0.07957747155 * (1.0 - g*g) / (denom * sqrt(denom));
                float3 column = IntegratedColumn(viewMass, sunMass, tau);
                float3 scatter = _SunColor.rgb * column *
                    (ray * phaseR + mie * phaseM * _SunGlowColor.rgb *
                     (clamp(_SunGlowIntensity, 0.0, 2.0) / 0.35));
                float daylight = 0.25 + 0.75 * sqrt(saturate(s.y));
                float3 sky = scatter * clamp(_AtmosphereExposure, 0.0, 32.0)
                             + 0.20 * gradient * daylight;
                float groundBlend = pow(saturate(-d.y), max(_AtmosphereFalloff, 0.1));
                sky = lerp(sky, _GroundColor.rgb * daylight, groundBlend);
                float3 transmittance = exp(-tau * sunMass);
                sky += visibility * disk * _SunDiskIntensity * _SunColor.rgb * transmittance;
                return sky;
            }

            float4 Frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                float3 d = normalize(input.direction);
                // The angle one pixel spans, so the moons' edges and shooting stars stay a pixel wide at any resolution.
                float pixelAngle = length(fwidth(d));
                if (NAAtmosphereReady())
                {
                    // Hillaire sky-view table, plus the sun disk dimmed by the air in front of it.
                    float3 toSun = normalize(_NAAtmosphereSunDirection.xyz);
                    float sunRadius = radians(max(_SunDiameter, 0.1) * 0.5);
                    float sunDisk = smoothstep(cos(sunRadius * 1.15), cos(sunRadius * 0.85),
                                               dot(d, toSun));
                    float3 sunTransmittance = NASampleTransmittance(
                        NACameraRadius(_NAAtmosphereCamera.y), d.y);
                    // A glow round the sun, as the eye and the haze see it, so the sun is never a hard pinpoint. Sun Glow
                    // Intensity scales it (0.35 = as designed). The disk and the glow are both hidden by the ground, and
                    // the glow fades out as the sun sinks to 3 degrees below the horizon: after that the sky tables' own
                    // twilight is all that is left of it. An older controller that lights the tables by a moon at night
                    // (_NAMoonDirection.w = 1) gets no sun at all.
                    float sunCos = dot(d, toSun);
                    float aureole = 1.2 * exp((sunCos - 1.0) * 5000.0) + 0.25 * exp((sunCos - 1.0) * 350.0) +
                        0.04 * exp((sunCos - 1.0) * 30.0);
                    float sunShown = smoothstep(-0.01, 0.0, d.y) * (_NAMoonDirection.w > 0.5 ? 0.0 : 1.0);
                    aureole *= clamp(_SunGlowIntensity, 0.0, 2.0) / 0.35 * smoothstep(-0.05, 0.0, toSun.y) * sunShown;
                    sunDisk *= sunShown;
                    float3 radiance = NASkyRadiance(d) + (sunDisk * _SunDiskIntensity + aureole * _SunGlowColor.rgb) *
                        _NAAtmosphereSun.rgb * sunTransmittance + NANightSky(d, pixelAngle);
                    return float4(NAWeatherSky(radiance, d, _WorldSpaceCameraPos), 1.0);
                }
                float y = d.y;
                float falloff = max(_AtmosphereFalloff, 0.1);
                float3 upper = lerp(_HorizonColor.rgb, _ZenithColor.rgb,
                                    pow(saturate(y), falloff));
                float3 lower = lerp(_HorizonColor.rgb, _GroundColor.rgb,
                                    pow(saturate(-y), falloff));
                float3 sky = y >= 0.0 ? upper : lower;
                float haze = exp(-abs(y) * 8.0) * saturate(_HorizonHaze);
                sky = lerp(sky, _HorizonColor.rgb, haze);

                float3 s = normalize(_SunDirection.xyz);
                float mu = clamp(dot(d, s), -1.0, 1.0);
                float radius = radians(max(_SunDiameter, 0.1) * 0.5);
                float disk = smoothstep(cos(radius * 1.15), cos(radius * 0.85), mu);
                float glow = pow(saturate(mu), 16.0);
                float visibility = smoothstep(-0.02, 0.0, y);
                float3 legacy = sky + visibility *
                    (_SunColor.rgb * disk * _SunDiskIntensity +
                     _SunGlowColor.rgb * glow * _SunGlowIntensity);
                float blend = saturate(_ScatteringBlend);
                // These older models know no twilight or night, so the time of day dims them and adds the night sky.
                float daylight = NASkyDaylight();
                float3 night = NANightSky(d, pixelAngle);
                if (blend <= 0.0)
                    return float4(NAWeatherSky(legacy * daylight + night, d, _WorldSpaceCameraPos), 1.0);
                float3 atmosphere = AtmosphereRadiance(d, s, sky, disk, visibility);
                return float4(NAWeatherSky(lerp(legacy, atmosphere, blend) * daylight + night, d, _WorldSpaceCameraPos), 1.0);
            }
            ENDHLSL
        }
    }
}
