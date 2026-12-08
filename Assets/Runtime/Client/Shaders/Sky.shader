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

            float4 Frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                float3 d = normalize(input.direction);
                float y = d.y;
                float falloff = max(_AtmosphereFalloff, 0.1);
                float3 upper = lerp(_HorizonColor.rgb, _ZenithColor.rgb,
                                    pow(saturate(y), falloff));
                float3 lower = lerp(_HorizonColor.rgb, _GroundColor.rgb,
                                    pow(saturate(-y), falloff));
                float3 sky = y >= 0.0 ? upper : lower;
                float haze = exp(-abs(y) * 8.0) * saturate(_HorizonHaze);
                sky = lerp(sky, _HorizonColor.rgb, haze);

                float mu = clamp(dot(d, normalize(_SunDirection.xyz)), -1.0, 1.0);
                float radius = radians(max(_SunDiameter, 0.1) * 0.5);
                float disk = smoothstep(cos(radius * 1.15), cos(radius * 0.85), mu);
                float glow = pow(saturate(mu), 16.0);
                float visibility = smoothstep(-0.02, 0.0, y);
                sky += visibility * (_SunColor.rgb * disk * _SunDiskIntensity
                                   + _SunGlowColor.rgb * glow * _SunGlowIntensity);
                return float4(sky, 1.0);
            }
            ENDHLSL
        }
    }
}
