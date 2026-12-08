Shader "Ninth Age/Grass"
{
    Properties
    {
        _DiagnosticColor("Diagnostic Grass Colour", Color) = (0.28, 0.42, 0.16, 1)
    }

    SubShader
    {
        Tags
        {
            "RenderPipeline" = "UniversalPipeline"
            "RenderType" = "Opaque"
            "Queue" = "Geometry"
        }

        Pass
        {
            Name "GrassForward"
            Tags { "LightMode" = "UniversalForwardOnly" }
            Cull Off
            ZWrite On
            ZTest LEqual

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex GrassVertex
            #pragma fragment GrassFragment

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Fog.hlsl"

            #define UNITY_INDIRECT_DRAW_ARGS IndirectDrawArgs
            #include "UnityIndirect.cginc"
            #include "GrassBlade.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _DiagnosticColor;
            CBUFFER_END

            StructuredBuffer<GrassBlade> _Blades;
            float4 _TerrainOrigin;

            struct GrassVaryings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                half fogFactor : TEXCOORD1;
            };

            GrassVaryings GrassVertex(
                uint vertexID : SV_VertexID,
                uint instanceID : SV_InstanceID)
            {
                InitIndirectDrawArgs(0);
                uint v = GetIndirectVertexID(vertexID);
                GrassBlade blade = _Blades[GetIndirectInstanceID(instanceID)];

                // Triangles: rootL/rootR/midL; rootR/midR/midL;
                // midL/midR/tip.
                float t = 0.0;
                float side = -1.0;
                if (v == 1u || v == 3u)
                {
                    side = 1.0;
                }
                else if (v == 2u || v == 5u || v == 6u)
                {
                    t = 0.5;
                }
                else if (v == 4u || v == 7u)
                {
                    t = 0.5;
                    side = 1.0;
                }
                else if (v == 8u)
                {
                    t = 1.0;
                    side = 0.0;
                }

                float height = blade.rootHeight.w;
                float halfWidth = blade.shape.x * 0.5 *
                    (t == 0.0 ? 1.0 : (t == 0.5 ? 0.45 : 0.0));
                float3 right = float3(blade.shape.y, 0.0, blade.shape.z);
                float3 forward = float3(-blade.shape.z, 0.0, blade.shape.y);

                float3 rootWS = blade.rootHeight.xyz + _TerrainOrigin.xyz;
                float3 positionWS = rootWS + float3(0.0, height * t, 0.0)
                    + right * (side * halfWidth)
                    + forward * (blade.shape.w * height * t * t);

                GrassVaryings output;
                output.positionWS = positionWS;
                output.positionCS = TransformWorldToHClip(positionWS);
                output.fogFactor = 0.0h;
            #if !defined(_FOG_FRAGMENT)
                output.fogFactor = ComputeFogFactor(output.positionCS.z);
            #endif
                return output;
            }

            half4 GrassFragment(GrassVaryings input) : SV_Target
            {
                half fog = InitializeInputDataFog(
                    float4(input.positionWS, 1.0), input.fogFactor);
                return half4(MixFog(_DiagnosticColor.rgb, fog), 1.0h);
            }
            ENDHLSL
        }
    }

    Fallback Off
}
